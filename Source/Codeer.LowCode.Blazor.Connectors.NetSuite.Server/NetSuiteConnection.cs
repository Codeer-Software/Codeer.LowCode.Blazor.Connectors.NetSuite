using Codeer.LowCode.Blazor.SystemSettings;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>
    /// NetSuite への接続 1 つ。アクセストークン・同時実行の枠を持つので、アプリの中で使い回す
    /// (<see cref="FromDataSources"/> は同じ設定に同じ接続を返す)。
    /// </summary>
    public sealed class NetSuiteConnection
    {
        static readonly ConcurrentDictionary<string, NetSuiteConnection> _shared = new();

        readonly HttpClient _http;
        readonly SemaphoreSlim _concurrency;
        readonly SemaphoreSlim _tokenLock = new(1, 1);
        string _accessToken = string.Empty;
        DateTime _accessTokenExpiresAt;

        public NetSuiteConnectionSettings Settings { get; }

        //テストで待ち時間を無くす・時刻を動かすための差し替え口
        internal Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;
        internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <param name="handler">HTTP の送信を差し替えるとき (プロキシ・テスト)。null なら既定。要求を自分で送り直すハンドラーは渡さない (書き込みが二重に送られる・送ったかどうかの判定が狂う)。</param>
        public NetSuiteConnection(NetSuiteConnectionSettings settings, HttpMessageHandler? handler = null)
        {
            settings.Validate();
            Settings = settings;
            //リダイレクトには従わない (書き込みが GET に化ける)。接続は数分で張り直す (DNS の変更に追従する)
            _http = handler == null
                ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
                : new HttpClient(handler, false);
            _http.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
            _concurrency = new SemaphoreSlim(settings.MaxConcurrency, settings.MaxConcurrency);
        }

        /// <summary>
        /// データソースの中から NetSuite 用 (ConnectionString が Provider=NetSuite) のものを接続にする。同じ設定には同じ接続を返す。
        /// </summary>
        public static List<NetSuiteConnection> FromDataSources(IEnumerable<DataSource> dataSources)
        {
            var list = new List<NetSuiteConnection>();
            foreach (var dataSource in dataSources)
            {
                var settings = NetSuiteConnectionSettings.FromDataSource(dataSource);
                if (settings == null) continue;
                list.Add(_shared.GetOrAdd(settings.GetIdentityKey(), _ => new NetSuiteConnection(settings)));
            }
            return list;
        }

        string RestUrl => Settings.ServiceUrl + "/services/rest";

        /// <summary>明細の行の項目のうち、SuiteQL の transactionline に列が無いと分かったもの (REST で読めない取引の明細を SuiteQL から読むときに調べて覚える)。</summary>
        internal ConcurrentDictionary<string, bool> UnknownLineColumns { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary><see cref="UnknownLineColumns"/> を調べるのを 1 度に 1 つにする (同じ一覧の行が並んで同じ列を調べない)。調べ終えた明細は <see cref="CheckedLineSublists"/> に入る。</summary>
        internal SemaphoreSlim UnknownLineColumnsLock { get; private set; } = new(1, 1);
        internal ConcurrentDictionary<string, bool> CheckedLineSublists { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        //ログインした人のトークン (ForUser で作った接続だけ)。null を返したら、この接続の認証 (連携用のロール) で送る
        Func<Task<NetSuiteUserToken?>>? _getUserToken;

        /// <summary>
        /// ログインした人のトークンで送る接続 (HTTP の接続・同時実行の枠は元の接続と共有する)。誰のトークンかは送るたびに <paramref name="getUserToken"/> に聞く。
        /// null が返ったら元の接続と同じ認証 (連携用のロール) で送る。
        /// 列の有無を覚える控えは共有しない (人によって読める列が違い得るので、ほかの人の読み出しに持ち込まない)。
        /// </summary>
        public NetSuiteConnection ForUser(Func<Task<NetSuiteUserToken?>> getUserToken)
        {
            var connection = (NetSuiteConnection)MemberwiseClone();
            connection._getUserToken = getUserToken;
            connection.UnknownLineColumns = new(StringComparer.OrdinalIgnoreCase);
            connection.UnknownLineColumnsLock = new(1, 1);
            connection.CheckedLineSublists = new(StringComparer.OrdinalIgnoreCase);
            return connection;
        }

        // ---------------------------------------------------------------- レコードの定義 (メタ情報の更新のときだけ読む)

        //取り込みを飛ばす失敗 (そのレコードが無い・読めない・SuiteQL の表が無い)。通信の失敗・認証の失敗はそのまま上げる (更新ごと止める)
        static bool IsUnreadable(NetSuiteException e) => e.Kind is NetSuiteErrorKind.NotFound or NetSuiteErrorKind.InvalidRequest or NetSuiteErrorKind.PermissionDenied;

        /// <summary>
        /// アカウントの全部のレコード種別の定義を NetSuite から読み、項目を SuiteQL で確かめて印を付ける (メタ情報の更新用。要求の数は、定義を読むのにレコード種別の数の 2 倍ほど + <see cref="CheckSuiteQlColumnsAsync"/> の分)。
        /// 取り込むのは、取引の対応表にある取引と、SuiteQL に同じ名前の表があるレコード (コネクターが一覧・検索で読めるもの)。
        /// 対応表に無い取引・SuiteQL の表が無いレコード・定義が読めないレコードは入れない。取引の後ろに、その明細の表を並べる。表名は小文字。
        /// </summary>
        /// <param name="progress">レコード種別を 1 つ読み終えるたびに知らせる先 (取り込まなかったものも含む)。続けて、項目を確かめる間は列のまとまりを 1 つ確かめ終えるたび。</param>
        /// <param name="cancellationToken">中止の合図。まだ始めていないレコード種別・問い合わせを送らずに OperationCanceledException で終わる (送った要求は応答まで待つ)。</param>
        internal async Task<List<NetSuiteRecordDefinition>> FetchRecordDefinitionsAsync(IProgress<NetSuiteMetadataProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var names = await FetchRecordTypesAsync();
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new NetSuiteMetadataProgress(Settings.Name, 0, names.Count, null));
            var completed = 0;
            //止める失敗 (通信・認証) が出たら、まだ始めていないレコードは読まない (残りの全部が再試行をやり切るのを待たない)
            var fetched = new NetSuiteRecordDefinition?[names.Count];
            //明細の行の定義 ($ref の先) は多くのレコードが同じものを指す。読めたものも無かったものも、この更新の間は 1 回だけ読む
            var references = new ConcurrentDictionary<string, Lazy<Task<JsonElement?>>>(StringComparer.OrdinalIgnoreCase);
            await Parallel.ForEachAsync(Enumerable.Range(0, names.Count), new ParallelOptions { MaxDegreeOfParallelism = Settings.MaxConcurrency, CancellationToken = cancellationToken },
                async (i, _) =>
                {
                    fetched[i] = await FetchReadableRecordDefinitionAsync(names[i], references);
                    progress?.Report(new NetSuiteMetadataProgress(Settings.Name, Interlocked.Increment(ref completed), names.Count, names[i]));
                });
            cancellationToken.ThrowIfCancellationRequested();
            var records = fetched.OfType<NetSuiteRecordDefinition>()
                .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Select(e => e.First()).ToList();
            //明細の表と同じ名前のレコードは入れない (その名前は読み取り専用の明細の表)
            var lineTables = records.SelectMany(e => e.CreateLineTables()).GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(e => e.Key, e => e.First(), StringComparer.OrdinalIgnoreCase);
            var list = new List<NetSuiteRecordDefinition>();
            foreach (var record in records.Where(e => !lineTables.ContainsKey(e.Name)).OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                list.Add(record);
                foreach (var line in record.CreateLineTables())
                {
                    if (lineTables.Remove(line.Name, out var table)) list.Add(table);
                }
            }
            await CheckSuiteQlColumnsAsync(list, progress, cancellationToken);
            return list;
        }

        //列を確かめる問い合わせ 1 回に並べる列の数
        const int ColumnCheckChunkSize = 40;

        /// <summary>SuiteQL が文を受け付けなかった (列が無い・その列に使えない書き方)。500 は一時的な障害でも返る。</summary>
        internal static bool IsQueryRejected(NetSuiteException e)
            => e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.InternalServerError;

        /// <summary>
        /// 定義の項目を SuiteQL で確かめて印を付ける (メタ情報の更新用):
        /// ・SuiteQL に同じ名前の列が無い項目 (<see cref="NetSuiteFieldDefinition.IsInSuiteQl"/> = false。値を保存しないカスタム項目・SuiteQL での名前が違う項目)
        /// ・長い文字の項目 (<see cref="NetSuiteFieldDefinition.IsLongText"/>。列どうしの = を SuiteQL が受け付けない文字の列)
        /// 列をまとめて問い合わせ、断られたまとまりだけ半分に分けて絞り込む (取引のレコードは同じ transaction の表なので、同じ列は 1 回だけ確かめる)。
        /// 確かめる表と列は、読み出しの文と同じ <see cref="NetSuiteRecordDefinition.GetSqlTable"/> / <see cref="NetSuiteRecordDefinition.GetSqlColumn"/> (取引のヘッダの一部は表・名前が違う)。
        /// 500 は一時的な障害でも返るので、最後の 1 列は 2 回とも断られたときだけ決め、決める直前にその表の必ず在る列 (id) が読めることを確かめる (読めなければ障害なので更新を失敗にする)。
        /// 始めに id が読めない表は、取引でないレコードの表 (定義を読むときに読めた表) なら障害なので更新を失敗にする。
        /// 取引の表 (transaction / transactionline。ロールで読めない 403 / 404 も含む) なら項目を確かめない (印なし)。ただし終わりに読めるようになっていたら、始めの失敗は障害なので更新を失敗にする。
        /// 要求の数は、列の数 / 40 の 2 倍ほど + 断られた列ごとに十数回。
        /// </summary>
        internal async Task CheckSuiteQlColumnsAsync(List<NetSuiteRecordDefinition> records, IProgress<NetSuiteMetadataProgress>? progress, CancellationToken cancellationToken)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var fields = records.SelectMany(record => record.Fields
                .Where(field => field.Kind is not (NetSuiteFieldKind.Sublist or NetSuiteFieldKind.Attachments) && !comparer.Equals(field.Column, record.KeyColumn))
                .Select(field => (Table: record.GetSqlTable(field.Column), Column: record.GetSqlColumn(field.Column), Field: field))).ToList();

            //unreadableToo: 表そのものが無い・ロールで読めない (403 / 404) も「断られた」に数える (取引の表の必ず在る列を読むときだけ)
            async Task<bool> IsAcceptedAsync(string sql, bool unreadableToo = false)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await QuerySuiteQlAsync(sql, new(), 1, 0);
                    return true;
                }
                catch (NetSuiteException e) when (IsQueryRejected(e) || (unreadableToo && IsUnreadable(e)))
                {
                    return false;
                }
            }
            static string KeySql(string table) => $"select nsc.id from {table} nsc";
            static NetSuiteException Unstable(string table)
                => new($"NetSuite did not accept queries on '{table}' for a while during the field check. Update the NetSuite metadata again.", NetSuiteErrorKind.ServiceUnavailable);

            //必ず在る列 (id) が読めるか。1 回の 500 では決めない
            async Task<bool> IsReadableAsync(string table) => await IsAcceptedAsync(KeySql(table)) || await IsAcceptedAsync(KeySql(table));

            //必ず在る列が読める表だけを確かめる。取引でないレコードの表は、定義を読むときに読めると確かめてあるので、読めなければ障害。
            //取引の表 (transaction / transactionline) はここが最初なので、読めなければ確かめない (列の有無を判断できないので印を付けない)
            var verified = records.Where(record => !record.IsLineTable && SuiteQl.GetTransactionType(record.Name) == null).Select(record => record.Name).ToHashSet(comparer);
            var tables = fields.Select(e => e.Table).Distinct(comparer).ToList();
            var readable = new ConcurrentDictionary<string, bool>(comparer);
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = Settings.MaxConcurrency, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(tables, parallel, async (table, _) =>
            {
                var isVerified = verified.Contains(table);
                readable[table] = isVerified ? await IsReadableAsync(table) : await IsAcceptedAsync(KeySql(table), true) || await IsAcceptedAsync(KeySql(table), true);
                if (!readable[table] && isVerified) throw Unstable(table);
            });

            List<(string Table, List<string> Columns)> Chunks(Func<NetSuiteFieldDefinition, bool> filter)
                => fields.Where(e => readable[e.Table] && filter(e.Field)).GroupBy(e => e.Table, comparer)
                    .SelectMany(g => g.Select(e => e.Column).Distinct(comparer).Chunk(ColumnCheckChunkSize).Select(c => (g.Key, c.ToList()))).ToList();
            var existenceChunks = Chunks(_ => true);
            var longTextChunks = Chunks(field => field.Kind == NetSuiteFieldKind.String);
            var total = existenceChunks.Count + longTextChunks.Count;
            var completed = 0;
            progress?.Report(new NetSuiteMetadataProgress(Settings.Name, 0, total, null, true));

            //断られた列を rejected に入れる
            async Task FindRejectedAsync(string table, List<string> columns, Func<string, List<string>, string> createSql, ConcurrentDictionary<(string, string), bool> rejected)
            {
                if (columns.Count == 0 || await IsAcceptedAsync(createSql(table, columns))) return;
                if (columns.Count == 1)
                {
                    if (await IsAcceptedAsync(createSql(table, columns))) return;
                    //決める直前に、表そのものは読めることを確かめる (障害の間に断られたものを「列が無い」「長い文字」と書かない)
                    if (!await IsReadableAsync(table)) throw Unstable(table);
                    rejected[(table.ToLowerInvariant(), columns[0].ToLowerInvariant())] = true;
                    return;
                }
                var half = columns.Count / 2;
                await FindRejectedAsync(table, columns.Take(half).ToList(), createSql, rejected);
                await FindRejectedAsync(table, columns.Skip(half).ToList(), createSql, rejected);
            }
            async Task RunAsync(List<(string Table, List<string> Columns)> chunks, Func<string, List<string>, string> createSql, ConcurrentDictionary<(string, string), bool> rejected, Func<string, string, bool>? skip = null)
            {
                await Parallel.ForEachAsync(chunks, parallel, async (chunk, _) =>
                {
                    await FindRejectedAsync(chunk.Table, skip == null ? chunk.Columns : chunk.Columns.Where(c => !skip(chunk.Table, c)).ToList(), createSql, rejected);
                    progress?.Report(new NetSuiteMetadataProgress(Settings.Name, Interlocked.Increment(ref completed), total, null, true));
                });
            }

            //列が在るか: 列を並べて 1 行読む
            var missing = new ConcurrentDictionary<(string, string), bool>();
            await RunAsync(existenceChunks, (table, columns) => $"select {string.Join(", ", columns.Select(c => "nsc." + c))} from {table} nsc", missing);
            bool IsMissing(string table, string column) => missing.ContainsKey((table.ToLowerInvariant(), column.ToLowerInvariant()));

            //長い文字の列か: 列どうしの = (行は読まない)。在る文字の列だけ
            var longText = new ConcurrentDictionary<(string, string), bool>();
            await RunAsync(longTextChunks, (table, columns) => $"select nsc.id from {table} nsc where 1=0 and ({string.Join(" or ", columns.Select(c => $"nsc.{c} = nsc.{c}"))})", longText, IsMissing);

            //始めに読めなかった表が読めるようになっていたら、始めの失敗は障害 (確かめていない項目を、確かめたファイルとして書かない)
            await Parallel.ForEachAsync(tables.Where(table => !readable[table]), parallel, async (table, _) =>
            {
                if (await IsAcceptedAsync(KeySql(table), true)) throw Unstable(table);
            });

            foreach (var (table, column, field) in fields)
            {
                field.IsInSuiteQl = !IsMissing(table, column);
                field.IsLongText = field.IsInSuiteQl && longText.ContainsKey((table.ToLowerInvariant(), column.ToLowerInvariant()));
            }
        }

        /// <summary>レコード種別の名前の一覧 (GET record/v1/metadata-catalog)。</summary>
        async Task<List<string>> FetchRecordTypesAsync()
        {
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{RestUrl}/record/v1/metadata-catalog"), true);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var names = new List<string>();
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } text)
                        names.Add(text);
                }
            }
            return names;
        }

        //取り込むレコードなら定義 (表名は小文字)。取り込まないなら null
        async Task<NetSuiteRecordDefinition?> FetchReadableRecordDefinitionAsync(string recordType, ConcurrentDictionary<string, Lazy<Task<JsonElement?>>> references)
        {
            var table = recordType.ToLowerInvariant();
            if (!NetSuiteRecordDefinition.IsCatalogName(recordType) || !SuiteQl.IsIdentifier(table)) return null;
            try
            {
                //取引は対応表で transaction の表に読み替える。ほかは SuiteQL に同じ名前の表があるものだけ (対応表に無い取引は SuiteQL の表が無いので入らない)
                if (SuiteQl.GetTransactionType(table) == null) await QuerySuiteQlAsync($"select id from {table}", new(), 1, 0);
                return await FetchRecordDefinitionAsync(recordType, table, references);
            }
            catch (NetSuiteException e) when (IsUnreadable(e))
            {
                return null;
            }
        }

        /// <summary>レコード種別 1 つの定義を NetSuite から読む。</summary>
        /// <param name="recordType">metadata-catalog の名前。</param>
        /// <param name="table">定義の名前 (表名)。</param>
        /// <param name="references">$ref の先の定義を覚えておく所 (何度も読むメタ情報の更新用)。null なら毎回読む。</param>
        internal async Task<NetSuiteRecordDefinition> FetchRecordDefinitionAsync(string recordType, string table, ConcurrentDictionary<string, Lazy<Task<JsonElement?>>>? references = null)
        {
            using var json = await GetSchemaAsync(recordType);
            //明細の行の定義 ($ref の先) は同じ metadata-catalog から読む。無ければその明細は列にしない
            return await NetSuiteRecordDefinition.FromJsonSchemaAsync(table, json.RootElement,
                name => references == null ? FetchReferenceAsync(name) : references.GetOrAdd(name, e => new Lazy<Task<JsonElement?>>(() => FetchReferenceAsync(e))).Value);
        }

        //$ref の先の定義。読めなければ null (通信・認証の失敗はそのまま上げる)
        async Task<JsonElement?> FetchReferenceAsync(string name)
        {
            try
            {
                using var target = await GetSchemaAsync(name);
                return target.RootElement.Clone();
            }
            catch (NetSuiteException e) when (IsUnreadable(e))
            {
                //明細の定義が読めないだけで、レコードごと使えなくしない
                return null;
            }
            catch (JsonException)
            {
                //JSON でない本文も同じ
                return null;
            }
        }

        async Task<JsonDocument> GetSchemaAsync(string name)
        {
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"{RestUrl}/record/v1/metadata-catalog/{Uri.EscapeDataString(name)}");
                request.Headers.Accept.ParseAdd("application/schema+json");
                return request;
            }, true);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        // ---------------------------------------------------------------- SuiteQL

        internal class SuiteQlPage
        {
            public List<Dictionary<string, string?>> Items { get; } = new();
            public bool HasMore { get; set; }
        }

        internal async Task<SuiteQlPage> QuerySuiteQlAsync(string query, List<string> parameters, int limit, int offset)
        {
            var body = new MemoryStream();
            using (var writer = new Utf8JsonWriter(body))
            {
                writer.WriteStartObject();
                writer.WriteString("q", query);
                if (parameters.Count != 0)
                {
                    writer.WriteStartArray("params");
                    foreach (var p in parameters) writer.WriteStringValue(p);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            var bytes = body.ToArray();

            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"{RestUrl}/query/v1/suiteql?limit={limit}&offset={offset}");
                request.Headers.TryAddWithoutValidation("Prefer", "transient");
                request.Content = new ByteArrayContent(bytes);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return request;
            }, true);

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var page = new SuiteQlPage();
            if (json.RootElement.TryGetProperty("hasMore", out var hasMore)) page.HasMore = hasMore.ValueKind == JsonValueKind.True;
            if (json.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in item.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Array || property.Value.ValueKind == JsonValueKind.Object) continue; //links
                        row[property.Name] = property.Value.ValueKind switch
                        {
                            JsonValueKind.Null => null,
                            JsonValueKind.String => property.Value.GetString(),
                            JsonValueKind.True => "T",
                            JsonValueKind.False => "F",
                            _ => property.Value.GetRawText(),
                        };
                    }
                    page.Items.Add(row);
                }
            }
            return page;
        }

        // ---------------------------------------------------------------- レコードの読み出し

        /// <summary>レコードを明細つきで読む (GET record/v1/{type}/{id}?expandSubResources=true)。対象が無ければ null。</summary>
        internal async Task<JsonDocument?> GetRecordAsync(string recordType, string id)
        {
            try
            {
                using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get,
                    $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}/{Uri.EscapeDataString(id)}?expandSubResources=true"), true);
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            }
            catch (NetSuiteException e) when (e.Kind == NetSuiteErrorKind.NotFound)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- レコードの書き込み

        /// <summary>レコードを作り、NetSuite が採番した internal ID を返す。</summary>
        internal async Task<string> CreateRecordAsync(string recordType, byte[] json)
        {
            using var response = await SendAsync(() => CreateWriteRequest(HttpMethod.Post, $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}", json), false);
            var location = response.Headers.Location?.ToString() ?? string.Empty;
            var id = location.TrimEnd('/').Split('/').LastOrDefault() ?? string.Empty;
            if (string.IsNullOrEmpty(id))
                throw new NetSuiteException($"NetSuite created a '{recordType}' record but did not return its id.", NetSuiteErrorKind.WriteResultUnknown);
            return Uri.UnescapeDataString(id);
        }

        /// <summary>レコードを更新する。対象が無ければ false。</summary>
        /// <param name="replace">要求に無い行を消す明細の REST 名 (?replace=)。空なら付けない。</param>
        internal async Task<bool> UpdateRecordAsync(string recordType, string id, byte[] json, IReadOnlyCollection<string>? replace = null)
        {
            var url = $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}/{Uri.EscapeDataString(id)}";
            if (replace != null && replace.Count != 0) url += "?replace=" + string.Join(",", replace.Select(Uri.EscapeDataString));
            try
            {
                using var response = await SendAsync(() => CreateWriteRequest(HttpMethod.Patch, url, json), false);
                return true;
            }
            catch (NetSuiteException e) when (e.Kind == NetSuiteErrorKind.NotFound)
            {
                return false;
            }
        }

        /// <summary>レコードを削除する。対象が無ければ false。</summary>
        internal async Task<bool> DeleteRecordAsync(string recordType, string id)
        {
            try
            {
                using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}/{Uri.EscapeDataString(id)}"), false);
                return true;
            }
            catch (NetSuiteException e) when (e.Kind == NetSuiteErrorKind.NotFound)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- 添付ファイル (文書サービスと !attach / !detach・保存検索)

        /// <summary>保存検索の結果を 1 回の要求で読む行数 (テストで小さくする)。</summary>
        internal int SavedSearchPageSize { get; set; } = 1000;

        //NetSuite のページ送りの上限 (1000 ページ)
        const int MaxSavedSearchPages = 1000;

        /// <summary>
        /// 接続の保存検索 (<see cref="NetSuiteConnectionSettings.AttachmentSavedSearchId"/>) を最後のページまで実行し、
        /// <paramref name="recordIds"/> のレコードに付いているファイルを返す (レコードの internal ID → ファイル。保存検索の結果の並び。同じ組は 1 つ)。
        /// 保存検索を設定していなければ空。読めない (HTTP の失敗・結果の形が違う・取引の ID の列が無い) ときは NetSuiteException (0 件として返さない)。
        /// </summary>
        internal async Task<Dictionary<string, List<NetSuiteAttachedFile>>> ReadAttachedFilesAsync(IReadOnlyCollection<string> recordIds)
        {
            var result = new Dictionary<string, List<NetSuiteAttachedFile>>(StringComparer.Ordinal);
            if (!Settings.HasAttachmentSavedSearch || recordIds.Count == 0) return result;
            var targets = recordIds.ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<(string, string)>();
            var search = Settings.AttachmentSavedSearchId;
            var limit = Math.Max(1, SavedSearchPageSize);
            for (int page = 0, offset = 0; ; page++, offset += limit)
            {
                if (MaxSavedSearchPages <= page)
                    throw new NetSuiteException($"Saved search '{search}' returned more than {MaxSavedSearchPages} pages. Narrow the criteria of the saved search.", NetSuiteErrorKind.InvalidRequest);
                JsonDocument json;
                try
                {
                    using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get,
                        $"{RestUrl}/query/v1/savedsearch/{Uri.EscapeDataString(search)}/result?limit={limit}&offset={offset}"), true);
                    json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                }
                catch (NetSuiteException e)
                {
                    throw new NetSuiteException($"The attached files could not be read with saved search '{search}'. {e.Message}", e.Kind, e);
                }
                catch (JsonException e)
                {
                    throw new NetSuiteException($"The attached files could not be read with saved search '{search}': the response is not JSON.", NetSuiteErrorKind.ServiceUnavailable, e);
                }
                using (json)
                {
                    var root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                        throw new NetSuiteException($"The attached files could not be read with saved search '{search}': the response has no items.", NetSuiteErrorKind.ServiceUnavailable);
                    var count = 0;
                    foreach (var item in items.EnumerateArray())
                    {
                        count++;
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var recordId = FindValue(item, Settings.AttachmentSearchRecordColumn, false);
                        //取引の行には必ず ID がある。無ければ列の名前の設定が違う (黙って 0 件にしない)
                        if (recordId == null)
                            throw new NetSuiteException($"Saved search '{search}' does not return the column '{Settings.AttachmentSearchRecordColumn}' " +
                                $"({nameof(NetSuiteConnectionSettings.AttachmentSearchRecordColumn)} of NetSuite data source '{Settings.Name}').", NetSuiteErrorKind.InvalidRequest);
                        if (!targets.Contains(recordId)) continue;
                        //ファイルの無い行 (保存検索で絞っていない) は飛ばす
                        var fileId = FindValue(item, Settings.AttachmentSearchFileColumn, false);
                        if (!NetSuiteAttachments.IsFileId(fileId) || !seen.Add((recordId, fileId!))) continue;
                        var name = FindValue(item, Settings.AttachmentSearchFileNameColumn, true);
                        var size = string.IsNullOrEmpty(Settings.AttachmentSearchFileSizeColumn) ? null : NetSuiteAttachments.ParseSize(FindValue(item, Settings.AttachmentSearchFileSizeColumn, false));
                        var type = string.IsNullOrEmpty(Settings.AttachmentSearchFileTypeColumn) ? null : FindValue(item, Settings.AttachmentSearchFileTypeColumn, true);
                        if (!result.TryGetValue(recordId, out var files)) result[recordId] = files = new();
                        files.Add(new NetSuiteAttachedFile(fileId!, string.IsNullOrEmpty(name) ? fileId! : name, size, type));
                    }
                    var hasMore = root.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True;
                    if (!hasMore) return result;
                    //続きがあると言いながら行が無ければ、最後まで読めない
                    if (count == 0)
                        throw new NetSuiteException($"The attached files could not be read with saved search '{search}': the next page could not be read.", NetSuiteErrorKind.ServiceUnavailable);
                }
            }
        }

        //結果の行の列 (名前の大文字・小文字は区別しない)。無い・空なら null
        static string? FindValue(JsonElement item, string column, bool preferName)
        {
            if (string.IsNullOrEmpty(column)) return null;
            if (item.TryGetProperty(column, out var value)) return NetSuiteAttachments.ReadSearchValue(value, preferName);
            foreach (var property in item.EnumerateObject())
            {
                if (string.Equals(property.Name, column, StringComparison.OrdinalIgnoreCase)) return NetSuiteAttachments.ReadSearchValue(property.Value, preferName);
            }
            return null;
        }

        /// <summary>
        /// ファイルを File Cabinet に登録し (POST document/v1/file/ の multipart: attributes と data)、ファイルの internal ID を返す (204 の x-ns-link の末尾)。
        /// 書き込みなので、結果が分からない失敗はやり直さない (WriteResultUnknown)。10 MB を超えて断られたら (413) 分かるエラーにする。
        /// </summary>
        internal async Task<string> UploadFileAsync(string folderId, string name, string contentType, byte[] content)
        {
            var attributes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["isLink"] = false,
                ["fileName"] = name,
                ["folder"] = new Dictionary<string, string> { ["id"] = folderId },
            });
            HttpResponseMessage response;
            try
            {
                response = await SendAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, $"{RestUrl}/document/v1/file/");
                    var multipart = new MultipartFormDataContent();
                    var attributesPart = new ByteArrayContent(attributes);
                    attributesPart.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    multipart.Add(attributesPart, "attributes");
                    var dataPart = new ByteArrayContent(content);
                    dataPart.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var type) ? type : new MediaTypeHeaderValue(NetSuiteAttachments.DefaultContentType);
                    //本当の名前は attributes の fileName。Content-Disposition に書けない文字 (" \ 制御文字) は置き換える (そのままだとヘッダーの組み立てで例外になる)
                    multipart.Add(dataPart, "data", ToHeaderFileName(name));
                    request.Content = multipart;
                    return request;
                }, false);
            }
            catch (NetSuiteException e) when (e.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                throw new NetSuiteException($"NetSuite did not accept '{name}' because it is too large (NetSuite accepts up to 10 MB per file).",
                    NetSuiteErrorKind.InvalidRequest, HttpStatusCode.RequestEntityTooLarge, e.ErrorCode, e.ErrorPath);
            }
            using (response)
            {
                var link = response.Headers.TryGetValues("x-ns-link", out var values) ? values.FirstOrDefault() : null;
                var id = (link ?? string.Empty).Trim().TrimEnd('/').Split('/').LastOrDefault();
                if (!NetSuiteAttachments.IsFileId(id))
                    throw new NetSuiteException($"NetSuite accepted the file '{name}' but did not return its id. Whether it was registered is unknown. Check the File Cabinet before retrying.",
                        NetSuiteErrorKind.WriteResultUnknown);
                return id!;
            }
        }

        /// <summary>multipart の data のファイル名: " と \ と制御文字を _ にした名前。</summary>
        internal static string ToHeaderFileName(string name)
            => new(name.Select(c => c == '"' || c == '\\' || char.IsControl(c) ? '_' : c).ToArray());

        /// <summary>登録済みのファイルをレコードに添付する (POST record/v1/{type}/{id}/!attach/file/{fileId}・本文なし)。</summary>
        internal async Task AttachFileAsync(string recordType, string recordId, string fileId)
        {
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post,
                $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}/{Uri.EscapeDataString(recordId)}/!attach/file/{Uri.EscapeDataString(fileId)}"), false);
        }

        /// <summary>ファイルをレコードから外す (POST record/v1/{type}/{id}/!detach/file/{fileId}・本文なし)。File Cabinet のファイルは残る。</summary>
        internal async Task DetachFileAsync(string recordType, string recordId, string fileId)
        {
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post,
                $"{RestUrl}/record/v1/{Uri.EscapeDataString(recordType)}/{Uri.EscapeDataString(recordId)}/!detach/file/{Uri.EscapeDataString(fileId)}"), false);
        }

        /// <summary>ファイルの中身を読む (GET document/v1/file/{id}/content)。読めなければ (403・404・10 MB 超の 413 など) NetSuiteException。</summary>
        internal async Task<byte[]> DownloadFileAsync(string fileId)
        {
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"{RestUrl}/document/v1/file/{Uri.EscapeDataString(fileId)}/content");
                request.Headers.Accept.ParseAdd("application/octet-stream");
                return request;
            }, true);
            return await response.Content.ReadAsByteArrayAsync();
        }

        static HttpRequestMessage CreateWriteRequest(HttpMethod method, string url, byte[] json)
        {
            var request = new HttpRequestMessage(method, url);
            //知らない項目名を黙って無視させない (無視されると「保存できたのに入っていない」になる)
            request.Headers.TryAddWithoutValidation("X-NetSuite-PropertyNameValidation", "Error");
            request.Headers.TryAddWithoutValidation("X-NetSuite-PropertyValueValidation", "Error");
            request.Content = new ByteArrayContent(json);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return request;
        }

        // ---------------------------------------------------------------- 送信

        const int MaxAttempts = 4;

        static bool IsRedirect(HttpResponseMessage response) => (int)response.StatusCode is >= 300 and < 400;

        //リダイレクトには従わない (トークンの要求も同じ)。たいていは ServiceUrl の誤り
        static NetSuiteException CreateRedirectException(HttpResponseMessage response)
            => new($"NetSuite: the server returned a redirect (HTTP {(int)response.StatusCode}). Redirects are not followed and the request was not processed. Check that ServiceUrl is the SuiteTalk URL of the account.",
                NetSuiteErrorKind.InvalidRequest, response.StatusCode, string.Empty, string.Empty);

        const string TlsFailedMessage = "Could not establish a TLS connection to NetSuite, so nothing was sent. Check the certificates trusted by this machine and whether a proxy inspects the connection.";

        //接続が出来る前の失敗 (名前の解決・接続・TLS・プロキシ)。要求は送られていない。HTTP の送信を差し替えたとき (テスト・プロキシ) など、分類の無い例外は「送られたかもしれない」として扱う
        static bool IsNotSent(Exception e)
            => e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError };

        /// <summary>
        /// つながる前の失敗 (名前の解決・接続・TLS) は何も送られていないので、書き込みでも「結果不明」にしない。TLS の失敗はやり直さない。リダイレクト (3xx) には従わずエラー。
        /// 認証を付けて送る。読み出し (isRead) は一時的な失敗をやり直す。書き込みは、実行されていないと分かる失敗 (401・429) だけやり直し、
        /// 送ったあと応答を受け取れなかった・サーバー側の失敗 (503 以外の 5xx) が返ったら「結果不明」にする (同じ作成をもう一度送らない)。
        /// </summary>
        async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, bool isRead)
        {
            await _concurrency.WaitAsync();
            try
            {
                var refreshedToken = false;
                string? rejectedToken = null;
                for (var attempt = 1; ; attempt++)
                {
                    var token = await GetAccessTokenAsync(rejectedToken);
                    HttpResponseMessage response;
                    using (var request = createRequest())
                    {
                        //本文の無い POST には空の本文を付ける (送る内容は同じ = Content-Length: 0)。本文の無い要求は、送った後に応答なしで切られると .NET が自動で送り直すので、
                        //添付の付け外しが 2 回以上動くことがある。本文があれば送り直されない
                        if (request.Method == HttpMethod.Post && request.Content == null) request.Content = new ByteArrayContent([]);
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        try
                        {
                            response = await _http.SendAsync(request);
                        }
                        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                        {
                            //TLS の握手が成り立たなかった (証明書を信頼できない・途中の機器が通信を差し替えている・バージョンの不一致)。要求もトークンも送られていない
                            //本文の無い書き込み (削除。POST には上で空の本文を付けている) は、送った後の切断を .NET が自動で送り直すことがあり、その送り直しの接続の失敗がここに来る。「送られていない」と言い切れないので結果不明のままにする
                            var isSentUncertain = !isRead && request.Content == null;
                            if (!isSentUncertain && e is HttpRequestException && e.InnerException is System.Security.Authentication.AuthenticationException)
                                throw new NetSuiteException(TlsFailedMessage, NetSuiteErrorKind.ServiceUnavailable, e);
                            //書き込みでも、つながる前の失敗なら「結果不明」にしない (送られていない)
                            if (!isRead && !isSentUncertain && IsNotSent(e))
                                throw new NetSuiteException("Could not connect to NetSuite, so nothing was sent.", NetSuiteErrorKind.ServiceUnavailable, e);
                            if (!isRead)
                                throw new NetSuiteException("The request was sent to NetSuite but no response was received. Whether it was processed is unknown. Check the record in NetSuite before retrying.", NetSuiteErrorKind.WriteResultUnknown, e);
                            if (attempt < MaxAttempts)
                            {
                                await Delay(GetBackoff(attempt, null));
                                continue;
                            }
                            //例外のメッセージにはホスト名 (アカウント ID) が入ることがあるので、詳細は InnerException だけに残す
                            throw new NetSuiteException("Could not reach NetSuite (network error or timeout).", NetSuiteErrorKind.ServiceUnavailable, e);
                        }
                    }

                    if (response.IsSuccessStatusCode) return response;

                    using (response)
                    {
                        //書き込みへのリダイレクトは、処理の後に返ることもあるので「処理されていない」と言い切らない
                        if (IsRedirect(response) && !isRead)
                            throw new NetSuiteException($"NetSuite: the server returned a redirect (HTTP {(int)response.StatusCode}) to a write request. Whether it was processed is unknown. Check the record in NetSuite before retrying, and check that ServiceUrl is the SuiteTalk URL of the account.",
                                NetSuiteErrorKind.WriteResultUnknown, response.StatusCode, string.Empty, string.Empty);
                        if (IsRedirect(response)) throw CreateRedirectException(response);
                        if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshedToken)
                        {
                            //トークンが切れた・失効した。取り直して 1 回だけやり直す
                            refreshedToken = true;
                            rejectedToken = token;
                            InvalidateAccessToken(token);
                            continue;
                        }
                        var isBusy = response.StatusCode == HttpStatusCode.TooManyRequests;
                        var isTemporary = response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                        if ((isBusy || (isRead && isTemporary)) && attempt < MaxAttempts)
                        {
                            await Delay(GetBackoff(attempt, response.Headers.RetryAfter?.Delta));
                            continue;
                        }
                        var exception = await CreateExceptionAsync(response);
                        //書き込みへのサーバー側の失敗 (503 = 受け付けていない、を除く 5xx) は、実行されたかどうかが分からない
                        if (!isRead && 500 <= (int)response.StatusCode && response.StatusCode != HttpStatusCode.ServiceUnavailable)
                            throw new NetSuiteException(exception.Message + " Whether the write was processed is unknown. Check the record in NetSuite before retrying.",
                                NetSuiteErrorKind.WriteResultUnknown, response.StatusCode, exception.ErrorCode, exception.ErrorPath);
                        throw exception;
                    }
                }
            }
            finally
            {
                _concurrency.Release();
            }
        }

        static TimeSpan GetBackoff(int attempt, TimeSpan? retryAfter)
        {
            if (retryAfter != null && TimeSpan.Zero < retryAfter && retryAfter < TimeSpan.FromSeconds(60)) return retryAfter.Value;
            return TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
        }

        static async Task<NetSuiteException> CreateExceptionAsync(HttpResponseMessage response)
        {
            var body = string.Empty;
            try { body = await response.Content.ReadAsStringAsync(); } catch { }

            string detail = string.Empty, code = string.Empty, path = string.Empty;
            try
            {
                using var json = JsonDocument.Parse(body);
                //ゲートウェイなどが返す、オブジェクトでない本文は読まない (ステータスだけで分類する)
                if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                if (json.RootElement.TryGetProperty("o:errorDetails", out var details) && details.ValueKind == JsonValueKind.Array)
                {
                    var messages = new List<string>();
                    foreach (var e in details.EnumerateArray())
                    {
                        if (e.TryGetProperty("detail", out var d)) messages.Add(d.GetString() ?? string.Empty);
                        if (string.IsNullOrEmpty(code) && e.TryGetProperty("o:errorCode", out var c)) code = c.GetString() ?? string.Empty;
                        if (string.IsNullOrEmpty(path) && e.TryGetProperty("o:errorPath", out var p)) path = p.GetString() ?? string.Empty;
                    }
                    detail = string.Join(" ", messages.Where(e => !string.IsNullOrEmpty(e)));
                }
                if (string.IsNullOrEmpty(detail) && json.RootElement.TryGetProperty("title", out var title)) detail = title.GetString() ?? string.Empty;
                if (string.IsNullOrEmpty(detail) && json.RootElement.TryGetProperty("error_description", out var description)) detail = description.GetString() ?? string.Empty;
                if (string.IsNullOrEmpty(detail) && json.RootElement.TryGetProperty("error", out var error)) detail = error.ToString();
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException) { }

            var kind = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => NetSuiteErrorKind.Authentication,
                HttpStatusCode.Forbidden => NetSuiteErrorKind.PermissionDenied,
                HttpStatusCode.NotFound => NetSuiteErrorKind.NotFound,
                HttpStatusCode.TooManyRequests => NetSuiteErrorKind.RateLimited,
                _ => (int)response.StatusCode >= 500 ? NetSuiteErrorKind.ServiceUnavailable : NetSuiteErrorKind.InvalidRequest,
            };
            if (string.IsNullOrEmpty(detail)) detail = $"HTTP {(int)response.StatusCode}";
            return new NetSuiteException($"NetSuite: {detail}", kind, response.StatusCode, code, path);
        }

        // ---------------------------------------------------------------- 認証 (OAuth 2.0 Client Credentials)

        void InvalidateAccessToken(string token)
        {
            if (_accessToken == token) _accessToken = string.Empty;
        }

        /// <param name="rejected">直前に 401 で断られたトークン (ログインした人のトークンの取り直しに使う)。</param>
        async Task<string> GetAccessTokenAsync(string? rejected = null)
        {
            //ログインした人のトークンで送る接続。その要求が NetSuite のアカウントでのログインでなければ、下の連携用の認証
            if (_getUserToken != null && await _getUserToken() is { } userToken) return await userToken.GetAccessTokenAsync(rejected);

            var token = _accessToken;
            if (!string.IsNullOrEmpty(token) && UtcNow() < _accessTokenExpiresAt) return token;

            await _tokenLock.WaitAsync();
            try
            {
                if (!string.IsNullOrEmpty(_accessToken) && UtcNow() < _accessTokenExpiresAt) return _accessToken;

                var tokenUrl = $"{RestUrl}/auth/oauth2/v1/token";
                using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl);
                request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
                    ["client_assertion"] = CreateClientAssertion(tokenUrl),
                });

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request);
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                {
                    //トークンを取る前なので、元の要求は送られていない
                    if (e is HttpRequestException && e.InnerException is System.Security.Authentication.AuthenticationException)
                        throw new NetSuiteException(TlsFailedMessage, NetSuiteErrorKind.ServiceUnavailable, e);
                    throw new NetSuiteException("Could not reach the NetSuite token endpoint (network error or timeout), so nothing was sent.", NetSuiteErrorKind.ServiceUnavailable, e);
                }
                using (response)
                {
                    if (IsRedirect(response)) throw CreateRedirectException(response);
                    if (!response.IsSuccessStatusCode)
                    {
                        var inner = await CreateExceptionAsync(response);
                        throw new NetSuiteException("NetSuite authentication failed. " + inner.Message, NetSuiteErrorKind.Authentication, response.StatusCode, inner.ErrorCode, inner.ErrorPath);
                    }
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var accessToken = json.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrEmpty(accessToken))
                        throw new NetSuiteException("NetSuite authentication failed. The token response has no access_token.", NetSuiteErrorKind.Authentication);
                    var expiresIn = 3600;
                    if (json.RootElement.TryGetProperty("expires_in", out var e))
                    {
                        if (e.ValueKind == JsonValueKind.Number) expiresIn = e.GetInt32();
                        else if (e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), out var parsed)) expiresIn = parsed;
                    }
                    //期限の少し前に取り直す
                    _accessTokenExpiresAt = UtcNow().AddSeconds(Math.Max(30, expiresIn - 120));
                    _accessToken = accessToken;
                    return accessToken;
                }
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        //署名した JWT (client assertion)。秘密鍵で署名し、NetSuite に登録した証明書 (kid) で検証される
        internal string CreateClientAssertion(string tokenUrl)
        {
            var algorithm = Settings.Algorithm.ToUpperInvariant();
            var now = new DateTimeOffset(DateTime.SpecifyKind(UtcNow(), DateTimeKind.Utc)).ToUnixTimeSeconds();

            var header = JsonSerializer.Serialize(new Dictionary<string, object> { ["typ"] = "JWT", ["alg"] = algorithm, ["kid"] = Settings.CertificateId });
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["iss"] = Settings.ClientId,
                ["scope"] = Settings.Scope.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries),
                ["aud"] = tokenUrl,
                ["iat"] = now,
                ["exp"] = now + 300,
            });
            var signingInput = Base64Url(Encoding.UTF8.GetBytes(header)) + "." + Base64Url(Encoding.UTF8.GetBytes(payload));
            var data = Encoding.ASCII.GetBytes(signingInput);

            var hash = (algorithm.Length < 3 ? string.Empty : algorithm[2..]) switch
            {
                "256" => HashAlgorithmName.SHA256,
                "384" => HashAlgorithmName.SHA384,
                "512" => HashAlgorithmName.SHA512,
                _ => throw new NetSuiteException($"NetSuite data source '{Settings.Name}': unsupported Algorithm '{Settings.Algorithm}'."),
            };
            var pem = GetPrivateKeyPem();
            byte[] signature;
            try
            {
                if (algorithm.StartsWith("PS"))
                {
                    using var rsa = RSA.Create();
                    rsa.ImportFromPem(pem);
                    signature = rsa.SignData(data, hash, RSASignaturePadding.Pss);
                }
                else if (algorithm.StartsWith("ES"))
                {
                    using var ecdsa = ECDsa.Create();
                    ecdsa.ImportFromPem(pem);
                    signature = ecdsa.SignData(data, hash);
                }
                else
                {
                    throw new NetSuiteException($"NetSuite data source '{Settings.Name}': unsupported Algorithm '{Settings.Algorithm}'.");
                }
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException)
            {
                //鍵の中身は例外に出さない
                throw new NetSuiteException($"NetSuite data source '{Settings.Name}': the private key could not be used with {algorithm}.", NetSuiteErrorKind.Authentication);
            }
            return signingInput + "." + Base64Url(signature);
        }

        string GetPrivateKeyPem()
        {
            if (!string.IsNullOrWhiteSpace(Settings.PrivateKey)) return Settings.PrivateKey.Replace("\\n", "\n");
            try
            {
                return File.ReadAllText(Settings.PrivateKeyPath);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new NetSuiteException($"NetSuite data source '{Settings.Name}': the private key file could not be read.", NetSuiteErrorKind.Authentication);
            }
        }

        static string Base64Url(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
