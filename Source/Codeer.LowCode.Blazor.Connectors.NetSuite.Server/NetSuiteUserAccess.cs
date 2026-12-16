using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>
    /// NetSuite のアカウントでログインした人のトークンで NetSuite を読み書きする (ログインした人の NetSuite のロールの権限になり、NetSuite の更新者もその人になる)。
    /// <see cref="NetSuiteLoginSettings.UseUserAccess"/> が true のときだけ働く。ログインのときに受け取ったトークン (アプリの Cookie に入っている) を使い、
    /// アクセストークンが切れたらリフレッシュトークンで取り直す (取り直したトークンはこのオブジェクトがメモリに持つ。Cookie は書き換えない)。
    /// アプリの中で 1 つを使い回す。
    /// NetSuite のアカウントでログインしていない要求 (パスワードでのログイン・ログインの処理の途中・ジョブなどの要求の外) は、データソースの接続 (連携用のロール) のままになる。
    /// NetSuite のアカウントでログインしているのにトークンが無い要求は、連携用のロールへ落とさずにエラーにする (ログインし直しを求める)。
    /// 要求の外で続く処理のうち、利用者の依頼で自由に読むもの (AI チャットのエージェントなど) は、<see cref="RememberAsync"/> で控えたその利用者のトークンで送る (<see cref="ApplyRemembered"/>)。
    /// </summary>
    public sealed class NetSuiteUserAccess
    {
        sealed class Entry
        {
            public string AccessToken { get; init; } = string.Empty;
            public DateTime ExpiresAt { get; init; }
            public string? RefreshToken { get; init; }
            public DateTime CreatedAt { get; init; }
        }

        /// <summary>REST Web Services を使うための scope。</summary>
        public const string RestScope = "rest_webservices";

        //期限の少し前に取り直す
        static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(2);
        //リフレッシュトークンの寿命 (7 日) を過ぎた控えは捨てる
        static readonly TimeSpan EntryLifetime = TimeSpan.FromDays(8);

        readonly NetSuiteLoginSettings _settings;
        readonly string _providerName;
        readonly HttpClient _http;
        readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

        internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <param name="settings">NetSuite のアカウントでのログインの設定 (ログインのプロバイダーに渡したものと同じ)。</param>
        /// <param name="providerName">ログインのプロバイダーの名前 (<see cref="NetSuiteLoginProvider"/> に渡したものと同じ)。</param>
        /// <param name="handler">HTTP の送信を差し替えるとき (プロキシ・テスト)。</param>
        public NetSuiteUserAccess(NetSuiteLoginSettings settings, string providerName = NetSuiteLoginProvider.DefaultName, HttpMessageHandler? handler = null)
        {
            _settings = settings;
            _providerName = providerName;
            _http = handler == null
                ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
                : new HttpClient(handler, false);
            _http.Timeout = TimeSpan.FromSeconds(100);
        }

        /// <summary>ログインした人の権限で読み書きする設定になっているか。</summary>
        public bool IsEnabled => _settings.IsConfigured && _settings.UseUserAccess;

        /// <summary>
        /// その要求でログインしている人のトークンで送る接続にする。設定がオフ・ログインの設定とアカウント (ServiceUrl) が違う接続はそのまま返す。
        /// 誰のトークンで送るかは送るたびに要求を見て決める (NetSuite のアカウントでログインしていなければデータソースの接続のまま)。
        /// </summary>
        public NetSuiteConnection Apply(NetSuiteConnection connection, IHttpContextAccessor? httpContextAccessor)
        {
            if (!IsEnabled || httpContextAccessor == null || !IsSameAccount(connection.Settings.ServiceUrl, _settings.ServiceUrl)) return connection;
            return connection.ForUser(() => GetTokenAsync(httpContextAccessor.HttpContext));
        }

        //利用者 ID → その利用者の最後の要求のログインのトークン (要求の外の処理は Cookie を読めないので、要求のたびに控える。このプロセスのメモリの中だけ)。
        //ログアウトでは消さない (ログアウトした後も動いている処理が、連携用のロールで読み続けないように)
        //NetSuite のアカウントでのログインなのにトークンが無ければ null を入れる (連携用のロールへ落とさずエラーにするため)
        readonly ConcurrentDictionary<string, NetSuiteUserToken?> _remembered = new(StringComparer.Ordinal);

        /// <summary>
        /// 認証の後のミドルウェアから要求のたびに呼ぶ。その利用者の今のログインのトークンを、要求の外で続く処理 (<see cref="ApplyRemembered"/>) のために控える。
        /// NetSuite のアカウントでのログインでなければ、その利用者の控えを消す。設定がオフ・未ログインなら何もしない。
        /// </summary>
        public async Task RememberAsync(HttpContext http)
        {
            if (!IsEnabled) return;
            var userId = LoginPrincipal.GetUserId(http.User);
            if (string.IsNullOrEmpty(userId)) return;
            var (isNetSuiteLogin, token) = await ReadTokenAsync(http);
            if (isNetSuiteLogin) _remembered[userId] = token;
            else _remembered.TryRemove(userId, out _);
        }

        /// <summary>
        /// 要求の外で続く処理 (AI チャットのエージェントなど、利用者の依頼で自由に読むもの) が、その利用者の今のログインのトークンで送る接続にする。
        /// その利用者の最後の要求 (<see cref="RememberAsync"/>) が NetSuite のアカウントでのログインならそのトークン、そうでなければデータソースの接続のまま。
        /// 誰のトークンで送るかは送るたびに決める。アプリが決めた処理 (ジョブなど) には使わない (データソースの接続のままにする)。
        /// </summary>
        /// <param name="userId">利用者 ID (<see cref="LoginPrincipal.GetUserId"/> の値)。</param>
        public NetSuiteConnection ApplyRemembered(NetSuiteConnection connection, string userId)
        {
            if (!IsEnabled || !IsSameAccount(connection.Settings.ServiceUrl, _settings.ServiceUrl)) return connection;
            return connection.ForUser(() => Task.FromResult(!_remembered.TryGetValue(userId, out var token) ? null : token ?? throw NoToken()));
        }

        static bool IsSameAccount(string a, string b)
            => Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) &&
                string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase) && x.Port == y.Port;

        /// <summary>
        /// その要求でログインしている人のトークン。NetSuite のアカウントでログインしていない (未ログイン・ほかの方法でのログイン) なら null (データソースの接続で送る)。
        /// NetSuite のアカウントでログインしているのに Cookie にトークンが無い (この設定をオンにする前のログイン・ネイティブアプリからのログインなど) ときは、
        /// データソースの接続 (連携用のロール) で送らずに、ログインし直しを求める例外 (<see cref="NetSuiteErrorKind.Authentication"/>)。
        /// </summary>
        public async Task<NetSuiteUserToken?> GetTokenAsync(HttpContext? http)
        {
            var (isNetSuiteLogin, token) = await ReadTokenAsync(http);
            if (!isNetSuiteLogin) return null;
            return token ?? throw NoToken();
        }

        //NetSuite のアカウントでのログインか・Cookie に入っているトークン
        async Task<(bool IsNetSuiteLogin, NetSuiteUserToken? Token)> ReadTokenAsync(HttpContext? http)
        {
            if (!IsEnabled || http == null) return (false, null);
            //認証の処理の途中 (Cookie の検証のイベントなど) では、まだ利用者が決まっていない
            var user = http.User;
            if (user?.Identity?.IsAuthenticated != true) return (false, null);
            if (!string.Equals(user.FindFirst(LoginPrincipal.IdpClaimType)?.Value, _providerName, StringComparison.OrdinalIgnoreCase)) return (false, null);
            var result = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!result.Succeeded || result.Properties == null) return (true, null);
            var accessToken = result.Properties.GetTokenValue("access_token");
            if (string.IsNullOrEmpty(accessToken)) return (true, null);
            DateTime? expiresAt = DateTimeOffset.TryParse(result.Properties.GetTokenValue("expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expires)
                ? expires.UtcDateTime : null;
            return (true, CreateToken(accessToken, expiresAt, result.Properties.GetTokenValue("refresh_token")));
        }

        static NetSuiteException NoToken()
            => new("The sign-in of the current user has no NetSuite token (it was made before reading and writing with the signed-in user's token was turned on, or from a native app). Sign out and sign in with NetSuite again.", NetSuiteErrorKind.Authentication);

        /// <summary>ログインのときに受け取ったトークンから、送るときに使うトークンを作る。</summary>
        /// <param name="expiresAt">アクセストークンの期限 (UTC)。分からなければ null (NetSuite に断られるまで使う)。</param>
        public NetSuiteUserToken CreateToken(string accessToken, DateTime? expiresAt, string? refreshToken)
            => new(this, accessToken, expiresAt, string.IsNullOrEmpty(refreshToken) ? null : refreshToken);

        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        internal async Task<string> GetAccessTokenAsync(NetSuiteUserToken token, string? rejected)
        {
            //ログインごとの控えの鍵 (リフレッシュトークンが無ければアクセストークン)
            var key = Hash(token.RefreshToken ?? token.AccessToken);
            string? Current()
            {
                if (_entries.TryGetValue(key, out var entry))
                    return UtcNow() < entry.ExpiresAt && entry.AccessToken != rejected ? entry.AccessToken : null;
                return (token.ExpiresAt == null || UtcNow() < token.ExpiresAt.Value - ExpiryMargin) && token.AccessToken != rejected ? token.AccessToken : null;
            }
            if (Current() is { } current) return current;

            var refreshLock = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await refreshLock.WaitAsync();
            try
            {
                //待っている間に、同じ人の別の要求が取り直した
                if (Current() is { } refreshed) return refreshed;
                var refreshToken = _entries.TryGetValue(key, out var previous) ? previous.RefreshToken ?? token.RefreshToken : token.RefreshToken;
                if (refreshToken == null) throw SignInExpired(null);
                var entry = await RefreshAsync(refreshToken);
                _entries[key] = entry;
                foreach (var old in _entries.Where(e => e.Value.CreatedAt + EntryLifetime < UtcNow()).Select(e => e.Key).ToList())
                {
                    _entries.TryRemove(old, out _);
                    _locks.TryRemove(old, out _);
                }
                return entry.AccessToken;
            }
            finally
            {
                refreshLock.Release();
            }
        }

        static NetSuiteException SignInExpired(Exception? inner)
            => new("The NetSuite sign-in of the current user has expired or was revoked. Sign out and sign in with NetSuite again.", NetSuiteErrorKind.Authentication, inner);

        async Task<Entry> RefreshAsync(string refreshToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.ServiceUrl.TrimEnd('/') + "/services/rest/auth/oauth2/v1/token");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.EscapeDataString(_settings.ClientId) + ":" + Uri.EscapeDataString(_settings.ClientSecret))));
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken });
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request);
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
            {
                //トークンを取る前なので、元の要求は送られていない
                throw new NetSuiteException("Could not reach the NetSuite token endpoint (network error or timeout), so nothing was sent.", NetSuiteErrorKind.ServiceUnavailable, e);
            }
            using (response)
            {
                var body = await response.Content.ReadAsStringAsync();
                //リフレッシュトークンが切れた (7 日)・取り消された
                if ((int)response.StatusCode is 400 or 401) throw SignInExpired(null);
                if (!response.IsSuccessStatusCode)
                    throw new NetSuiteException($"NetSuite: the token of the current user could not be refreshed (HTTP {(int)response.StatusCode}).", NetSuiteErrorKind.ServiceUnavailable);
                try
                {
                    using var json = JsonDocument.Parse(body);
                    var accessToken = json.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() : null;
                    if (string.IsNullOrEmpty(accessToken)) throw SignInExpired(null);
                    var expiresIn = 3600;
                    if (json.RootElement.TryGetProperty("expires_in", out var e))
                    {
                        if (e.ValueKind == JsonValueKind.Number) expiresIn = e.GetInt32();
                        else if (e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), out var parsed)) expiresIn = parsed;
                    }
                    var now = UtcNow();
                    return new Entry
                    {
                        AccessToken = accessToken,
                        ExpiresAt = now.AddSeconds(Math.Max(30, expiresIn - ExpiryMargin.TotalSeconds)),
                        //取り直しのたびに新しいリフレッシュトークンを返す設定なら、次はそれを使う
                        RefreshToken = json.RootElement.TryGetProperty("refresh_token", out var r) && !string.IsNullOrEmpty(r.GetString()) ? r.GetString() : refreshToken,
                        CreatedAt = now,
                    };
                }
                catch (JsonException e)
                {
                    throw SignInExpired(e);
                }
            }
        }
    }

    /// <summary>ログインした人 1 人のトークン (<see cref="NetSuiteUserAccess"/> が作る)。値は外に出さない。</summary>
    public sealed class NetSuiteUserToken
    {
        readonly NetSuiteUserAccess _owner;
        internal string AccessToken { get; }
        internal DateTime? ExpiresAt { get; }
        internal string? RefreshToken { get; }

        internal NetSuiteUserToken(NetSuiteUserAccess owner, string accessToken, DateTime? expiresAt, string? refreshToken)
        {
            _owner = owner;
            AccessToken = accessToken;
            ExpiresAt = expiresAt;
            RefreshToken = refreshToken;
        }

        /// <param name="rejected">NetSuite が 401 で断ったトークン (これ以外のトークンを返す。取り直せなければログインし直しを求めるエラー)。</param>
        internal Task<string> GetAccessTokenAsync(string? rejected) => _owner.GetAccessTokenAsync(this, rejected);
    }
}
