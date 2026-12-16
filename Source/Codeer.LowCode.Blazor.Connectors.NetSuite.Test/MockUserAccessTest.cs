using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// ログインした人のトークンで NetSuite を読み書きする (<see cref="NetSuiteUserAccess"/>)。モックのログイン (認可コード + PKCE・scope に rest_webservices) で
    /// 従業員ごとのトークンを取り、要求が誰のトークンで届いたか (<c>MockNetSuite.RequestEmployees</c>) を確かめる。
    /// </summary>
    public class MockUserAccessTest
    {
        const string ClientId = "test-client";
        const string ClientSecret = "test-secret";
        const string RedirectUri = "https://app.example.com/signin-netsuite";

        MockHarness _h = null!;
        HttpClient _client = null!;
        NetSuiteUserAccess _access = null!;
        DateTime _now;

        [SetUp]
        public async Task SetUp()
        {
            _h = await MockHarness.StartAsync();
            _client = _h.CreateClient();
            _now = DateTime.UtcNow;
            _access = new NetSuiteUserAccess(Settings(), handler: _h.Handler) { UtcNow = () => _now };
        }

        [TearDown]
        public async Task TearDown()
        {
            _client.Dispose();
            await _h.DisposeAsync();
        }

        static NetSuiteLoginSettings Settings(bool useUserAccess = true, string serviceUrl = MockHarness.ServiceUrl)
            => new() { ClientId = ClientId, ClientSecret = ClientSecret, ServiceUrl = serviceUrl, UseUserAccess = useUserAccess };

        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        //モックのログイン画面で従業員を選び、認可コードをトークンにする
        async Task<(string AccessToken, string? RefreshToken)> SignInAsync(string employeeId, string scope = "openid email rest_webservices")
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var form = new Dictionary<string, string>
            {
                ["client_id"] = ClientId, ["redirect_uri"] = RedirectUri, ["response_type"] = "code", ["response_mode"] = "query", ["scope"] = scope,
                ["state"] = "s", ["nonce"] = "n", ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256",
                ["employee"] = employeeId,
            };
            using var authorized = await _client.PostAsync("/app/login/oauth2/authorize.nl", new FormUrlEncodedContent(form));
            Assert.That(authorized.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            var code = authorized.Headers.Location!.Query.TrimStart('?').Split('&').Select(e => e.Split('=', 2)).First(e => e[0] == "code")[1];
            using var response = await _client.PostAsync("/services/rest/auth/oauth2/v1/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = Uri.UnescapeDataString(code), ["redirect_uri"] = RedirectUri, ["code_verifier"] = verifier,
                ["client_id"] = ClientId, ["client_secret"] = ClientSecret,
            }));
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            return (body["access_token"]!.GetValue<string>(), body["refresh_token"]?.GetValue<string>());
        }

        async Task<NetSuiteUserToken> SignInTokenAsync(string employeeId, DateTime? expiresAt = null)
        {
            var (accessToken, refreshToken) = await SignInAsync(employeeId);
            return _access.CreateToken(accessToken, expiresAt, refreshToken);
        }

        NetSuiteConnector ConnectorFor(NetSuiteUserToken? token)
            => new(_h.Connection.ForUser(() => Task.FromResult(token)), _h.Project.MetadataFile);

        static Task<ConnectorSelectResult> ReadCustomersAsync(NetSuiteConnector connector) => connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = "customer" },
            Columns = { new ConnectorColumnRef { Name = "id" }, new ConnectorColumnRef { Name = "companyname" } },
            Limit = 5,
        });

        //ここから後の要求が誰のトークンで届いたか
        List<long?> EmployeesSince(int start) => _h.Mock.RequestEmployees.Skip(start).ToList();

        [Test]
        public async Task 読み出しはログインした人のトークンで送り_連携用のトークンは取らない()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2"));
            var start = _h.Mock.RequestEmployees.Count;
            var issued = _h.Mock.IssuedTokenCount;

            var result = await ReadCustomersAsync(connector);

            Assert.That(result.Rows, Has.Count.EqualTo(5));
            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(2L));
            Assert.That(_h.Mock.IssuedTokenCount, Is.EqualTo(issued));
        }

        [Test]
        public async Task 人ごとに別のトークンで送る()
        {
            var first = ConnectorFor(await SignInTokenAsync("1"));
            var second = ConnectorFor(await SignInTokenAsync("3"));
            var start = _h.Mock.RequestEmployees.Count;

            await ReadCustomersAsync(first);
            var middle = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(second);

            Assert.That(_h.Mock.RequestEmployees.Skip(start).Take(middle - start), Is.Not.Empty.And.All.EqualTo(1L));
            Assert.That(EmployeesSince(middle), Is.Not.Empty.And.All.EqualTo(3L));
        }

        [Test]
        public async Task 書き込みもログインした人のトークンで送る()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2"));
            var start = _h.Mock.RequestEmployees.Count;

            var result = await connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "customer",
                Values = { new ConnectorColumnValue { ColumnName = "email", Value = "changed@example.com" } },
                Key = { new ConnectorColumnValue { ColumnName = "id", Value = "1" } },
            });

            Assert.That(result.IsUpdated, Is.True);
            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(2L));
            Assert.That(_h.Recorder.Requests.Count(e => e.Method == HttpMethod.Patch), Is.EqualTo(1));
        }

        [Test]
        public async Task NetSuiteのアカウントでログインしていない要求は連携用のトークンで送る()
        {
            var connector = ConnectorFor(null);
            var start = _h.Mock.RequestEmployees.Count;

            await ReadCustomersAsync(connector);

            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.Null);
        }

        [Test]
        public async Task アクセストークンが断られたら取り直して1回だけやり直し_次からは取り直したトークンを使う()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2"));
            //発行済みのアクセストークンを全部無効にする (リフレッシュトークンは生きている)
            _h.Mock.RevokeTokens();
            var start = _h.Mock.RequestEmployees.Count;

            await ReadCustomersAsync(connector);
            await ReadCustomersAsync(connector);

            Assert.That(_h.Mock.RefreshedTokenCount, Is.EqualTo(1));
            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(2L));
        }

        [Test]
        public async Task 期限の切れたアクセストークンは送る前に取り直す()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2", _now.AddMinutes(1)));
            _h.Recorder.Clear();

            await ReadCustomersAsync(connector);

            Assert.That(_h.Mock.RefreshedTokenCount, Is.EqualTo(1));
            //断られてからの取り直しではない
            Assert.That(_h.Recorder.Requests.Count(e => e.Path.EndsWith("/suiteql")), Is.EqualTo(1));
        }

        [Test]
        public async Task 取り直したトークンも期限が来たらまた取り直す()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2", _now.AddMinutes(1)));
            await ReadCustomersAsync(connector);

            _now = _now.AddMinutes(59);
            await ReadCustomersAsync(connector);

            Assert.That(_h.Mock.RefreshedTokenCount, Is.EqualTo(2));
        }

        [Test]
        public async Task 並んだ要求の取り直しは1回()
        {
            var token = await SignInTokenAsync("2", _now.AddMinutes(1));

            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ReadCustomersAsync(ConnectorFor(token))));

            Assert.That(_h.Mock.RefreshedTokenCount, Is.EqualTo(1));
        }

        [Test]
        public async Task リフレッシュトークンが無効ならログインし直しを求めるエラーで_連携用のトークンでは送らない()
        {
            var connector = ConnectorFor(await SignInTokenAsync("2", _now.AddMinutes(1)));
            _h.Mock.RevokeRefreshTokens();
            var start = _h.Mock.RequestEmployees.Count;

            var e = Assert.ThrowsAsync<NetSuiteException>(() => ReadCustomersAsync(connector))!;

            Assert.That(e.Kind, Is.EqualTo(NetSuiteErrorKind.Authentication));
            Assert.That(e.Message, Does.Contain("sign in with NetSuite again"));
            Assert.That(EmployeesSince(start), Is.Empty);
        }

        [Test]
        public async Task scopeにrest_webservicesが無いログインのトークンではRESTを呼べない()
        {
            var (accessToken, refreshToken) = await SignInAsync("2", "openid email");
            Assert.That(refreshToken, Is.Null);
            var connector = ConnectorFor(_access.CreateToken(accessToken, null, null));

            var e = Assert.ThrowsAsync<NetSuiteException>(() => ReadCustomersAsync(connector))!;

            Assert.That(e.Kind, Is.EqualTo(NetSuiteErrorKind.Authentication));
        }

        // ---------------------------------------------------------------- 設定・要求からのトークン

        static List<string> Scopes(NetSuiteLoginSettings settings)
        {
            var options = new OpenIdConnectOptions();
            new NetSuiteLoginProvider(settings).Configure(options);
            return options.Scope.ToList();
        }

        [Test]
        public void ログインが求めるscopeは_設定がオンのときだけrest_webservicesを含む()
        {
            Assert.That(Scopes(Settings(false)), Is.EqualTo(new[] { "openid", "email" }));
            Assert.That(Scopes(Settings(true)), Is.EqualTo(new[] { "openid", "email", "rest_webservices" }));
        }

        [Test]
        public void 設定がオフ_アカウントが違う接続はそのまま返す()
        {
            var accessor = new HttpContextAccessor();
            Assert.That(new NetSuiteUserAccess(Settings(false)).Apply(_h.Connection, accessor), Is.SameAs(_h.Connection));
            Assert.That(new NetSuiteUserAccess(Settings(true, "https://other.example.com")).Apply(_h.Connection, accessor), Is.SameAs(_h.Connection));
            Assert.That(_access.Apply(_h.Connection, null), Is.SameAs(_h.Connection));
            Assert.That(_access.Apply(_h.Connection, accessor), Is.Not.SameAs(_h.Connection));
        }

        //Cookie の認証の結果 (プリンシパルとトークン) を決まった値で返す
        sealed class FakeAuthentication(AuthenticateResult result) : IAuthenticationService
        {
            public int Calls;
            public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            {
                Calls++;
                return Task.FromResult(scheme == CookieAuthenticationDefaults.AuthenticationScheme ? result : AuthenticateResult.NoResult());
            }
            public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
            public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
            public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => throw new NotSupportedException();
            public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        }

        static (HttpContext Http, FakeAuthentication Authentication) Request(string? provider, string? accessToken, string? refreshToken, bool setUser = true)
        {
            var principal = provider == null ? new ClaimsPrincipal(new ClaimsIdentity()) : LoginPrincipal.Create("U1", "User 1", provider);
            var properties = new AuthenticationProperties();
            var tokens = new List<AuthenticationToken>();
            if (accessToken != null) tokens.Add(new AuthenticationToken { Name = "access_token", Value = accessToken });
            if (refreshToken != null) tokens.Add(new AuthenticationToken { Name = "refresh_token", Value = refreshToken });
            properties.StoreTokens(tokens);
            var authentication = new FakeAuthentication(AuthenticateResult.Success(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme)));
            var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton<IAuthenticationService>(authentication).BuildServiceProvider() };
            if (setUser) http.User = principal;
            return (http, authentication);
        }

        [Test]
        public async Task 要求のCookieのトークンで送る()
        {
            var (accessToken, refreshToken) = await SignInAsync("3");
            var accessor = new HttpContextAccessor { HttpContext = Request(NetSuiteLoginProvider.DefaultName, accessToken, refreshToken).Http };
            var connector = new NetSuiteConnector(_access.Apply(_h.Connection, accessor), _h.Project.MetadataFile);
            var start = _h.Mock.RequestEmployees.Count;

            await ReadCustomersAsync(connector);

            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(3L));
        }

        [Test]
        public async Task ほかの方法でのログイン_未ログインは連携用の接続のまま_NetSuiteのログインでトークンが無ければログインし直し()
        {
            Assert.That(await _access.GetTokenAsync(null), Is.Null);
            //パスワードなど、ほかの方法でのログイン (Cookie は読まない)
            var password = Request("Password", "x", "y");
            Assert.That(await _access.GetTokenAsync(password.Http), Is.Null);
            Assert.That(password.Authentication.Calls, Is.EqualTo(0));
            //認証の処理の途中 (まだ利用者が決まっていない)
            var unauthenticated = Request(NetSuiteLoginProvider.DefaultName, "x", "y", setUser: false);
            Assert.That(await _access.GetTokenAsync(unauthenticated.Http), Is.Null);
            Assert.That(unauthenticated.Authentication.Calls, Is.EqualTo(0));
            //NetSuite のアカウントでのログインなのにトークンが無い (設定をオンにする前のログインなど) は、連携用へ落とさずログインし直しを求める
            var noToken = Assert.ThrowsAsync<NetSuiteException>(() => _access.GetTokenAsync(Request(NetSuiteLoginProvider.DefaultName, null, null).Http))!;
            Assert.That(noToken.Kind, Is.EqualTo(NetSuiteErrorKind.Authentication));
            Assert.That(noToken.Message, Does.Contain("sign in with NetSuite again"));
            Assert.That(await _access.GetTokenAsync(Request(NetSuiteLoginProvider.DefaultName, "x", "y").Http), Is.Not.Null);
        }

        [Test]
        public async Task 要求の外の処理は控えたその利用者のトークンで送り_ほかの方法のログインの要求で連携用に戻る()
        {
            var (accessToken, refreshToken) = await SignInAsync("3");
            //要求の外の処理の接続 (利用者 ID だけで作る)。誰のトークンで送るかは送るたびに決まる
            var connector = new NetSuiteConnector(_access.ApplyRemembered(_h.Connection, "U1"), _h.Project.MetadataFile);

            //まだ要求を受けていない利用者は連携用の接続
            var start = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(connector);
            Assert.That(EmployeesSince(start), Has.None.EqualTo(3L));

            //NetSuite のアカウントでログインした要求が来た後は、その人のトークン (ほかの利用者の控えは使わない)
            await _access.RememberAsync(Request(NetSuiteLoginProvider.DefaultName, accessToken, refreshToken).Http);
            start = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(connector);
            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(3L));
            start = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(new NetSuiteConnector(_access.ApplyRemembered(_h.Connection, "U2"), _h.Project.MetadataFile));
            Assert.That(EmployeesSince(start), Has.None.EqualTo(3L));

            //未ログインの要求 (ログアウトの後など) では控えを消さない
            await _access.RememberAsync(Request(null, null, null).Http);
            start = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(connector);
            Assert.That(EmployeesSince(start), Is.Not.Empty.And.All.EqualTo(3L));

            //NetSuite のアカウントでのログインなのにトークンが無い要求の後は、連携用へ落とさずログインし直しを求める (ミドルウェアは例外にしない)
            await _access.RememberAsync(Request(NetSuiteLoginProvider.DefaultName, null, null).Http);
            start = _h.Mock.RequestEmployees.Count;
            var noToken = Assert.ThrowsAsync(Is.InstanceOf<Exception>(), () => ReadCustomersAsync(connector))!;
            Assert.That(noToken.ToString(), Does.Contain("sign in with NetSuite again"));
            Assert.That(EmployeesSince(start), Is.Empty);

            //同じ利用者がほかの方法でログインした要求が来たら、連携用の接続に戻る
            await _access.RememberAsync(Request("Password", null, null).Http);
            start = _h.Mock.RequestEmployees.Count;
            await ReadCustomersAsync(connector);
            Assert.That(EmployeesSince(start), Has.None.EqualTo(3L));
        }
    }
}
