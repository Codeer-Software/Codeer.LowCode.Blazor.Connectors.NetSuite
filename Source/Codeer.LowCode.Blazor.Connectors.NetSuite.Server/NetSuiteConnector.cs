using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using System.Globalization;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>
    /// NetSuite のデータソース 1 つを受け持つコネクター。本体が渡す問い合わせを、読み出し・集計は SuiteQL に、作成・更新・削除は REST のレコード操作にする。
    /// ホストは DbAccessor の Connectors に渡す: <c>new DbAccessor(dataSources) { Connectors = connections.Select(e => new NetSuiteConnector(e, metadataFile)).ToArray() }</c>。
    /// NetSuite への書き込みはトランザクションに入らない (1 件ごとに確定し、ロールバックで戻らない)。
    /// </summary>
    public class NetSuiteConnector : IDataSourceConnector
    {
        /// <summary>
        /// REST で読む列 (SuiteQL に列が無い項目) の型名 (<see cref="DbColumnDefinition.RawDbTypeName"/>) の先頭に付く印。後ろは種類 ("REST NUMBER" など)。
        /// この列は、レコードを行ごとに REST で読んで値にする。読み書きはできるが、検索条件・並び・集計・リンクには使えない。
        /// </summary>
        public const string RestColumnTypePrefix = "REST ";

        const int MaxPageSize = 1000;

        readonly NetSuiteConnection _connection;
        readonly NetSuiteMetadataFile _metadataFile;

        /// <param name="connection">NetSuite への接続 (<see cref="NetSuiteConnection.FromDataSources"/>)。</param>
        /// <param name="metadataFile">
        /// 表の定義の出所。表の定義はこのファイルから読み、NetSuite に取りに行かない (ファイルに無いレコードは読み書きしない)。
        /// デザイナは <see cref="NetSuiteMetadataFile.FromProject"/>、Web アプリは <see cref="NetSuiteMetadataFile.FromDeployedDesign"/>。
        /// </param>
        public NetSuiteConnector(NetSuiteConnection connection, NetSuiteMetadataFile metadataFile)
        {
            _connection = connection;
            _metadataFile = metadataFile;
        }

        internal NetSuiteConnection Connection => _connection;

        public string DataSourceName => _connection.Settings.Name;

        //1 回の読み書きの間は同じ定義を使う (配られたデザインが途中で差し替わっても混ざらない)
        internal Definitions GetDefinitions() => new(_metadataFile, DataSourceName, _metadataFile.Load(DataSourceName));

        internal sealed class Definitions
        {
            readonly NetSuiteMetadataFile _file;
            readonly string _dataSourceName;

            public NetSuiteMetadata Metadata { get; }

            public Definitions(NetSuiteMetadataFile file, string dataSourceName, NetSuiteMetadata metadata)
            {
                _file = file;
                _dataSourceName = dataSourceName;
                Metadata = metadata;
            }

            /// <summary>レコードか明細の表の定義。ファイルに無ければ、メタ情報の更新 (と配り直し) を案内するエラー。</summary>
            public NetSuiteRecordDefinition Get(string table) => Metadata.Find(table) ?? throw _file.RecordNotFound(_dataSourceName, table);
        }

        // ---------------------------------------------------------------- 定義

        public Task<List<DbTableDefinition>> GetTableDefinitionsAsync()
            => Task.FromResult(GetDefinitions().Metadata.Records.Select(e => e.ToTableDefinition()).ToList());

        //レコード型は大文字・小文字を区別せずに探し、定義の名前は来た名前で返す (本体は名前の違う定義を例外にする)
        public Task<DbTableDefinition?> GetTableDefinitionAsync(string tableName)
        {
            var definition = GetDefinitions().Get(tableName).ToTableDefinition();
            definition.Name = tableName;
            return Task.FromResult<DbTableDefinition?>(definition);
        }

        // ---------------------------------------------------------------- 読み出し

        public async Task<ConnectorSelectResult> SelectAsync(ConnectorSelectQuery query)
        {
            var definitions = GetDefinitions();
            var select = SuiteQlBuilder.Select(query, definitions.Get);
            var items = await ReadAsync(select);
            var rows = items.Select(e => ToRow(select, e)).ToList();
            if (select.Sublists.Count != 0 || select.RestColumns.Count != 0) await ReadRecordColumnsAsync(definitions, select, items, rows);
            if (select.Attachments.Count != 0) await ReadAttachmentsAsync(select, items, rows);
            var result = new ConnectorSelectResult { Rows = rows };
            //件数は count の文で数える (SuiteQL の応答の totalResults は実物で確かめていない。Docs/03 の Q-D6)
            if (query.IncludeTotalCount) result.TotalCount = await CountCoreAsync(SuiteQlBuilder.Count(query.Source, definitions.Get));
            return result;
        }

        //条件に合う行の数 (コネクターの口ではない。書き込みの前の確かめに使う)
        async Task<int> CountAsync(ConnectorRowSource source)
            => await CountCoreAsync(SuiteQlBuilder.Count(source, GetDefinitions().Get));

        async Task<int> CountCoreAsync(SuiteQlSelect select)
        {
            var items = await ReadAsync(select);
            //結果は 1 行 1 列 (列名は見ない)
            var text = items.FirstOrDefault()?.Values.FirstOrDefault();
            //空・数でない応答を 0 件と読まない (書き込みの前の確かめが「行が無い」と取り違える)
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count
                : throw new NetSuiteException($"The count query returned an unexpected result ('{text}').");
        }

        public async Task<ConnectorAggregateResult> AggregateAsync(ConnectorAggregateQuery query)
        {
            var aggregate = SuiteQlBuilder.Aggregate(query, GetDefinitions().Get);
            var select = aggregate.Select;
            var items = await ReadAsync(select);
            var result = new ConnectorAggregateResult();
            var columns = select.Columns.ToDictionary(e => e.SourceName);
            object? Get(Dictionary<string, string?> item, string name)
                => ConvertResult(columns[name], item.TryGetValue(name, out var text) ? text : null);
            foreach (var item in items)
            {
                result.Rows.Add(new ConnectorAggregateRow
                {
                    GroupValues = query.Groups.Select((_, i) => Get(item, "g" + i.ToString(CultureInfo.InvariantCulture))).ToArray(),
                    GroupDisplayValues = query.Groups.Select((group, i) => group.DisplayColumn == null ? null : Get(item, "d" + i.ToString(CultureInfo.InvariantCulture))).ToArray(),
                    MeasureValues = query.Measures.Select((_, i) => Get(item, "m" + i.ToString(CultureInfo.InvariantCulture))).ToArray(),
                });
            }
            //条件に合った行の数: 全部のグループが返っている (絞り込みも上限も無い) ならグループごとの行の数の合計。そうでなければ数え直す
            var counts = new SuiteQlSelect { Sql = aggregate.CountSql, Parameters = select.Parameters, Columns = { SuiteQlBuilder.CountColumn }, SourceColumns = select.SourceColumns };
            result.TotalCount = query.Having.Count == 0 && query.Limit == null
                ? items.Sum(e => int.TryParse(e.GetValueOrDefault("n"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
                : await CountCoreAsync(counts);
            //グループの総数を数え直すのは上限を当てたときだけ
            result.GroupCount = query.Limit != null && aggregate.GroupCountSql != null
                ? await CountCoreAsync(new SuiteQlSelect { Sql = aggregate.GroupCountSql, Parameters = select.Parameters, Columns = { SuiteQlBuilder.CountColumn }, SourceColumns = select.SourceColumns })
                : items.Count;
            return result;
        }

        //文を読む。文が受け付けられなかったら、SuiteQL に無い列を名指しする
        async Task<List<Dictionary<string, string?>>> ReadAsync(SuiteQlSelect select)
        {
            try
            {
                return await ReadItemsAsync(select);
            }
            catch (NetSuiteException e) when (IsQueryRejected(e))
            {
                throw await FindUnknownColumnsAsync(select, e) ?? e;
            }
        }

        //どの表にも必ず在る列
        const string KeyColumn = "id";

        //列が在るかを確かめる文 (1 行だけ読む)
        static string ProbeSql(string column, string table) => $"select nsc.{column} from {table} nsc";

        //その表の必ず在る列だけの問い合わせが通るか (通らなければ、障害などで列の有無を判断できない)
        async Task<bool> CanReadKeyAsync(string table, string keyColumn = KeyColumn)
        {
            try
            {
                await _connection.QuerySuiteQlAsync(ProbeSql(keyColumn, table), new(), 1, 0);
                return true;
            }
            catch (NetSuiteException e) when (IsQueryRejected(e))
            {
                return false;
            }
        }

        /// <summary>
        /// 列を 1 つずつ読んで、SuiteQL に無い列を見分ける (結果は列ごとに「無い」)。skip が true の列は確かめない。
        /// 断られた列は、もう 1 回だけ同じ問い合わせをして、2 回とも断られたときだけ無いとする
        /// (500 は一時的な障害でも、本当に無い列でも返るので、1 回の 500 では決めない。確かめ直すのは無いと出た列だけ)。
        /// </summary>
        async Task<bool[]> ProbeColumnsAsync(List<(string Column, string Table)> columns, List<bool>? skip = null)
        {
            async Task<bool> IsRejectedAsync(int i)
            {
                try
                {
                    await _connection.QuerySuiteQlAsync(ProbeSql(columns[i].Column, columns[i].Table), new(), 1, 0);
                    return false;
                }
                catch (NetSuiteException e) when (IsQueryRejected(e))
                {
                    return true;
                }
            }
            var unknown = new bool[columns.Count];
            await Task.WhenAll(Enumerable.Range(0, columns.Count).Where(i => skip?[i] != true).Select(async i =>
            {
                if (await IsRejectedAsync(i)) unknown[i] = await IsRejectedAsync(i);
            }));
            return unknown;
        }

        //確かめた列 (id を除く) が 2 つ以上あって全部読めない: 列が無いのではなく障害の見込みなので、無い列とは言わない
        static bool IsAllUnknown(bool[] unknown, int checkedCount) => 2 <= checkedCount && unknown.Count(e => e) == checkedCount;

        //SuiteQL が文そのものを受け付けなかった (400。transaction の表は無い列で 500 を返す)
        static bool IsQueryRejected(NetSuiteException e) => NetSuiteConnection.IsQueryRejected(e);

        //レコードの定義 (REST のメタデータ) にあっても、SuiteQL には列が無い項目がある。NetSuite はどの列かを言わないことがある (transaction の表は 500 だけ返す) ので、
        //文が受け付けられなかったときだけ、その文が使う列を 1 つずつ読んで、無い列を名指しする。
        //500 は NetSuite 側の一時的な障害でも返るので、無い列と言うのは、必ず在る列 (id) だけの同じ形の問い合わせが通ったときだけ。
        //id も読めない・使った列が全部読めない (障害の見込み)・全部読めた なら null (元のエラーをそのまま返す)
        async Task<NetSuiteException?> FindUnknownColumnsAsync(SuiteQlSelect select, NetSuiteException error)
        {
            var unknown = new bool[select.SourceColumns.Count];
            //必ず在る列は id。SuiteQL だけで読む表は、定義に書かれた行を指す列 (id が無い表がある)
            var metadata = GetDefinitions().Metadata;
            string Key(SuiteQlSourceColumn column) => metadata.Find(column.Record)?.QueryKey ?? KeyColumn;
            bool IsKey(SuiteQlSourceColumn column) => string.Equals(column.Column, Key(column), StringComparison.OrdinalIgnoreCase);
            try
            {
                foreach (var (table, key) in select.SourceColumns.Select(e => (e.SqlTable, Key(e))).Distinct())
                {
                    if (!await CanReadKeyAsync(table, key)) return null;
                }
                //必ず在る列は上で読めた
                var probed = await ProbeColumnsAsync(select.SourceColumns.Select(e => (e.SqlColumn, e.SqlTable)).ToList(), select.SourceColumns.Select(IsKey).ToList());
                for (var i = 0; i < unknown.Length; i++) unknown[i] = probed[i];
            }
            catch (NetSuiteException)
            {
                //確かめる途中で別の失敗 (通信・認証・混雑) が出たら、元のエラーを返す
                return null;
            }
            if (IsAllUnknown(unknown, select.SourceColumns.Count(e => !IsKey(e)))) return null;
            var fields = select.SourceColumns.Where((_, i) => unknown[i]).Select(e => $"'{e.Column}' of record type '{e.Record}'").ToList();
            if (fields.Count == 0) return null;
            return new NetSuiteException(
                $"NetSuite cannot read the following field(s) with SuiteQL: {string.Join(", ", fields)}. " +
                "They exist in the record (REST) but not as SuiteQL columns. Update the NetSuite metadata in the designer: after the update, such fields of a record are read through REST " +
                $"(they can be read as columns of the main record and saved, but not used in a search condition, a sort, an aggregate or through a link), and such fields of a line table are no longer columns. ({error.Message})",
                NetSuiteErrorKind.NotSupported, error);
        }

        //添付の列: 読んだ行の全部を、保存検索 1 回 (最後のページまで) で引き当てる。保存検索が未設定なら空
        async Task ReadAttachmentsAsync(SuiteQlSelect select, List<Dictionary<string, string?>> items, List<object?[]> rows)
        {
            var ids = items.Select(e => e.TryGetValue(select.IdSourceName, out var id) ? id : null).ToList();
            var files = await _connection.ReadAttachedFilesAsync(ids.OfType<string>().Where(e => e.Length != 0).Distinct().ToList());
            for (var i = 0; i < rows.Count; i++)
            {
                var value = ids[i] is { } id && files.TryGetValue(id, out var list) ? NetSuiteAttachments.ToColumnValue(list) : null;
                foreach (var column in select.Attachments) rows[i][column.Index] = value;
            }
        }

        async Task<List<Dictionary<string, string?>>> ReadItemsAsync(SuiteQlSelect select)
        {
            var items = new List<Dictionary<string, string?>>();
            if (select.Limit == 0) return items;

            if (select.Limit is int limit)
            {
                //1 回の要求は 1000 行まで、offset は limit の倍数でなければならない。本体はページの頭 (limit の倍数) を渡すのでそのまま読む
                if (limit <= MaxPageSize && select.Offset % limit == 0)
                {
                    var page = await _connection.QuerySuiteQlAsync(select.Sql, select.Parameters, limit, select.Offset);
                    items.AddRange(page.Items);
                    return items;
                }
                //それ以外 (1000 行を超える・倍数でない offset) は 1000 行の区切りで読み、要る範囲だけ取り出す
                var skip = select.Offset % MaxPageSize;
                for (var offset = select.Offset - skip; items.Count < skip + limit; offset += MaxPageSize)
                {
                    var page = await _connection.QuerySuiteQlAsync(select.Sql, select.Parameters, MaxPageSize, offset);
                    items.AddRange(page.Items);
                    if (!page.HasMore || page.Items.Count == 0) break;
                }
                return items.Skip(skip).Take(limit).ToList();
            }

            for (var offset = 0; ; offset += MaxPageSize)
            {
                var page = await _connection.QuerySuiteQlAsync(select.Sql, select.Parameters, MaxPageSize, offset);
                items.AddRange(page.Items);
                //多すぎる結果を黙って切り捨てない
                if (_connection.Settings.MaxRows < items.Count)
                    throw new NetSuiteException($"The query returned more than {_connection.Settings.MaxRows} rows (MaxRows of the NetSuite data source). Narrow the condition or use paging.", NetSuiteErrorKind.InvalidRequest);
                if (!page.HasMore || page.Items.Count == 0) break;
            }
            return items;
        }

        //明細の列: 行ごとにレコードを明細つきで読み、行の JSON 配列の文字列にする (同時に送る数は接続の同時実行の枠まで)
        //明細の列と REST で読む項目の列を、行ごとにレコードを REST で 1 回読んで埋める
        async Task ReadRecordColumnsAsync(Definitions definitions, SuiteQlSelect select, List<Dictionary<string, string?>> items, List<object?[]> rows)
        {
            await Task.WhenAll(items.Select(async (item, index) =>
            {
                var row = rows[index];
                item.TryGetValue(select.IdSourceName, out var id);
                JsonDocument? document;
                var isRestRecord = true;
                try
                {
                    document = string.IsNullOrEmpty(id) ? null : await _connection.GetRecordAsync(select.Table, id);
                }
                catch (NetSuiteException e) when (e.StatusCode == System.Net.HttpStatusCode.BadRequest && (select.Sublists.Count == 0 || CanReadLinesBySuiteQl(select)))
                {
                    //REST がレコードの読み出しを断る取引がある (ワークフローでロックされた取引など)。明細の行は SuiteQL から読む。REST で読む項目は読めないので空
                    document = select.Sublists.Count == 0 ? null : await ReadLinesBySuiteQlAsync(definitions, select.Table, select.Sublists[0].Sublist!, id!);
                    isRestRecord = false;
                }
                using var record = document;
                foreach (var column in select.Sublists)
                {
                    //読んでいる間に消されたレコードは明細なし
                    row[column.Index] = record == null ? null : NetSuiteSublistJson.ToColumnValue(record.RootElement, column.Sublist!);
                }
                foreach (var column in select.RestColumns)
                {
                    row[column.Index] = record == null || !isRestRecord ? null : ToRestColumnValue(record.RootElement, column.RestField!);
                }
            }));
        }

        /// <summary>
        /// レコード (REST の GET の応答) の項目の値を、列の型の値にする (SuiteQL に列が無い項目用)。
        /// 参照・選択は id の文字、日付は DateOnly、日時は UTC の DateTime。値が無い・列の型に読めない形 (入れ子のレコード・配列) は null。
        /// </summary>
        internal static object? ToRestColumnValue(JsonElement record, NetSuiteFieldDefinition field)
        {
            if (record.ValueKind != JsonValueKind.Object || !record.TryGetProperty(field.RestName, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Object)
            {
                //参照・選択は {id, refName}。それ以外の入れ子 (サブレコード・集まり) は列の値にしない
                if (!value.TryGetProperty("id", out var id) || value.TryGetProperty("items", out _)) return null;
                value = id;
            }
            string? text;
            switch (value.ValueKind)
            {
                case JsonValueKind.String: text = value.GetString(); break;
                case JsonValueKind.Number: text = value.GetRawText(); break;
                case JsonValueKind.True: text = "T"; break;
                case JsonValueKind.False: text = "F"; break;
                default: return null;
            }
            if (string.IsNullOrEmpty(text)) return null;
            switch (field.Kind)
            {
                case NetSuiteFieldKind.Boolean:
                    return text == "T" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
                case NetSuiteFieldKind.Integer:
                    return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) ? integer : null;
                case NetSuiteFieldKind.Number:
                    return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
                case NetSuiteFieldKind.Date:
                    //REST の日付は yyyy-MM-dd (時刻つきで返っても日付の部分だけを読む)
                    return 10 <= text.Length && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
                case NetSuiteFieldKind.DateTime:
                    //REST の日時は時差つき (Z)。SuiteQL で読む日時と同じく UTC の値にする
                    return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dateTime)
                        ? DateTime.SpecifyKind(dateTime.UtcDateTime, DateTimeKind.Unspecified) : null;
                default:
                    return text;
            }
        }

        //読む明細の列が、transactionline の行がそのまま行になる明細 (明細の表にしているもの) だけか
        static bool CanReadLinesBySuiteQl(SuiteQlSelect select)
            => SuiteQl.GetLineSublist(select.Table) is { } sublist && select.Sublists.Count != 0 &&
                select.Sublists.All(e => string.Equals(e.Sublist!.RestName, sublist, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 取引の明細の行を SuiteQL の transactionline から読み、REST の応答と同じ形 ({"明細":{"items":[...]}}) にする (REST で読めない取引用)。
        /// 値は明細の表と同じ読み替え (符号・日時は UTC)。参照の表示名は BUILTIN.DF。SuiteQL に列が無い項目は入らない (REST で読める取引より項目が少ない)。
        /// 列が無い項目は、メタ情報の更新のときに明細の表の項目に付けた印 (<see cref="NetSuiteFieldDefinition.IsInSuiteQl"/>) で外す。
        /// 印の無い項目で文が断られたときだけ、列を 1 つずつ調べて覚える (確かめる前の版が書いたメタ情報・更新の後に無くなった列)。
        /// </summary>
        async Task<JsonDocument> ReadLinesBySuiteQlAsync(Definitions definitions, string table, NetSuiteFieldDefinition sublist, string id)
        {
            //種別は組み込みの対応表の値。列の名前は IsIdentifier を通ったものだけ
            var type = SuiteQl.GetTransactionType(table)!;
            //この明細の表 (メタ情報の更新のときに、項目を transactionline で確かめてある)
            var lineTable = definitions.Metadata.Records.FirstOrDefault(e => string.Equals(e.LineParent, table, StringComparison.OrdinalIgnoreCase) && e.LineSublist == sublist.RestName);
            var candidates = sublist.SublistFields.Where(e => e.RestName != NetSuiteSublistJson.LineKey && SuiteQl.IsIdentifier(e.Column) &&
                e.Kind is not (NetSuiteFieldKind.Sublist or NetSuiteFieldKind.Attachments) &&
                lineTable?.FindByColumn(e.Column) is not { IsInSuiteQl: false }).ToList();
            var checkedKey = table + "/" + sublist.RestName;
            for (var attempt = 0; ; attempt++)
            {
                var fields = candidates.Where(e => !_connection.UnknownLineColumns.ContainsKey(e.Column)).ToList();
                var items = new List<string> { "tl.id as nsline" };
                for (var i = 0; i < fields.Count; i++)
                {
                    var column = "tl." + fields[i].Column;
                    items.Add(fields[i].Kind switch
                    {
                        NetSuiteFieldKind.Date => $"TO_CHAR({column}, '{SuiteQl.DateFormat}') as c{i}",
                        NetSuiteFieldKind.DateTime => $"TO_CHAR(SYS_EXTRACT_UTC({column}), '{SuiteQl.DateTimeFormat}') as c{i}",
                        NetSuiteFieldKind.Reference => $"{column} as c{i}, BUILTIN.DF({column}) as n{i}",
                        _ => SuiteQl.IsReversedLineColumn(table, fields[i].Column) ? $"(- {column}) as c{i}" : $"{column} as c{i}",
                    });
                }
                var sql = $"select {string.Join(", ", items)} from transactionline tl inner join transaction t on t.id = tl.transaction" +
                    $" where t.type = '{type}' and tl.mainline = 'F' and tl.taxline = 'F' and tl.transaction = ? order by tl.linesequencenumber, tl.id";
                var rows = new List<Dictionary<string, string?>>();
                try
                {
                    for (var offset = 0; ; offset += MaxPageSize)
                    {
                        var page = await _connection.QuerySuiteQlAsync(sql, new() { id }, MaxPageSize, offset);
                        rows.AddRange(page.Items);
                        if (!page.HasMore) break;
                    }
                }
                catch (NetSuiteException e) when (attempt == 0 && IsQueryRejected(e))
                {
                    //行の項目のうち transactionline に列が無いものを調べて覚え、それを外してもう一度読む。調べるのは明細ごとに 1 回 (並んで読んでいるほかの行は待って、結果を使う)
                    await _connection.UnknownLineColumnsLock.WaitAsync();
                    try
                    {
                        if (_connection.CheckedLineSublists.ContainsKey(checkedKey))
                        {
                            //待っている間にほかの行が調べ終えた。読む列が変わらないなら元のエラー
                            if (fields.All(f => !_connection.UnknownLineColumns.ContainsKey(f.Column))) throw;
                            continue;
                        }
                        //必ず在る列だけの問い合わせが通らないなら、障害などで列の有無を判断できない。覚えずに元のエラー (次に読むときまた確かめる)
                        if (!await CanReadKeyAsync("transactionline")) throw;
                        var unknown = await ProbeColumnsAsync(fields.Select(e => (e.Column, "transactionline")).ToList());
                        //全部読めないのは障害の見込み。覚えずに元のエラー
                        if (IsAllUnknown(unknown, fields.Count)) throw;
                        for (var i = 0; i < fields.Count; i++)
                        {
                            if (unknown[i]) _connection.UnknownLineColumns[fields[i].Column] = true;
                        }
                        _connection.CheckedLineSublists[checkedKey] = true;
                        if (!unknown.Any(x => x)) throw;
                    }
                    finally
                    {
                        _connection.UnknownLineColumnsLock.Release();
                    }
                    continue;
                }

                var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteStartObject(sublist.RestName);
                    writer.WriteStartArray("items");
                    foreach (var row in rows)
                    {
                        writer.WriteStartObject();
                        if (row.TryGetValue("nsline", out var line) && long.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lineNumber)) writer.WriteNumber(NetSuiteSublistJson.LineKey, lineNumber);
                        for (var i = 0; i < fields.Count; i++)
                        {
                            if (!row.TryGetValue("c" + i, out var text) || text == null) continue;
                            var name = fields[i].RestName;
                            switch (fields[i].Kind)
                            {
                                case NetSuiteFieldKind.Reference:
                                    writer.WriteStartObject(name);
                                    writer.WriteString("id", text);
                                    if (row.TryGetValue("n" + i, out var display) && display != null) writer.WriteString("refName", display);
                                    writer.WriteEndObject();
                                    break;
                                case NetSuiteFieldKind.Boolean:
                                    writer.WriteBoolean(name, text == "T" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase));
                                    break;
                                case NetSuiteFieldKind.Integer or NetSuiteFieldKind.Number when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number):
                                    writer.WriteNumber(name, number);
                                    break;
                                case NetSuiteFieldKind.DateTime when DateTime.TryParseExact(text, SuiteQl.DateTimeFormatNet, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime):
                                    writer.WriteString(name, dateTime.ToString(SuiteQl.RestDateTimeFormatNet, CultureInfo.InvariantCulture));
                                    break;
                                default:
                                    writer.WriteString(name, text);
                                    break;
                            }
                        }
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                return JsonDocument.Parse(stream.ToArray());
            }
        }

        //本体に返す 1 行 (読む列の順の値の配列。明細・添付の列は後で入れる)
        static object?[] ToRow(SuiteQlSelect select, Dictionary<string, string?> item)
        {
            var row = new object?[select.ColumnCount];
            foreach (var column in select.Columns)
            {
                //SuiteQL の結果は値が無い列を省く
                item.TryGetValue(column.SourceName, out var text);
                row[column.Index] = ConvertResult(column, text);
            }
            return row;
        }

        static object? ConvertResult(SuiteQlResultColumn column, string? text)
        {
            if (text == null) return null;
            switch (column.Kind)
            {
                case NetSuiteFieldKind.Boolean:
                    return text == "T" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
                case NetSuiteFieldKind.Integer:
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) return integer;
                    break;
                case NetSuiteFieldKind.Number:
                    if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
                    break;
                case NetSuiteFieldKind.Date:
                    if (DateOnly.TryParseExact(text, SuiteQl.DateFormatNet, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
                    break;
                case NetSuiteFieldKind.DateTime:
                    if (DateTime.TryParseExact(text, SuiteQl.DateTimeFormatNet, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)) return dateTime;
                    break;
                case null:
                    if (column.IsNumericExpression && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        return value == decimal.Truncate(value) && long.MinValue <= value && value <= long.MaxValue ? (long)value : value;
                    break;
            }
            return text;
        }

        // ---------------------------------------------------------------- 書き込み

        public async Task<ConnectorInsertResult> InsertAsync(ConnectorInsertCommand command)
        {
            var definitions = GetDefinitions();
            var definition = GetWritable(definitions, command.TableName);
            if (command.KeyColumnNames.Count != 1 || !string.Equals(command.KeyColumnNames[0], "id", StringComparison.OrdinalIgnoreCase))
                throw new NetSuiteException("The Id field of a NetSuite module must be bound to the column 'id'.");
            var values = command.Values.Select(e => (Column: e.ColumnName, e.Value)).ToList();
            //作成では足すファイルだけ (外す指定は見ない)。レコードの作成が成功して internal ID が決まってから、登録 → 添付
            var change = GetAttachmentChange(definition, values);
            var body = await CreateRecordBodyAsync(definition, values, null);
            //REST の URL はメタ情報の名前 (来た名前は大文字・小文字が違うことがある)
            var id = await _connection.CreateRecordAsync(definition.Name, body!.Json);
            if (change is { Additions.Count: > 0 }) await ApplyAttachmentsAsync(definition.Name, id, change.Additions, Array.Empty<string>());
            return new ConnectorInsertResult { KeyValues = [id] };
        }

        public async Task<ConnectorUpdateResult> UpdateAsync(ConnectorUpdateCommand command)
        {
            var definitions = GetDefinitions();
            var definition = GetWritable(definitions, command.TableName);
            var id = GetId(command.Key);
            var hasOtherConditions = command.ExpectedVersion != null || command.Where != null;
            if (hasOtherConditions && !await ExistsAsync(command)) return new ConnectorUpdateResult { IsUpdated = false };

            var values = command.Values.Select(e => (Column: e.ColumnName, e.Value)).ToList();
            var change = GetAttachmentChange(definition, values);
            var body = await CreateRecordBodyAsync(definition, values, id);
            if (body == null) return new ConnectorUpdateResult { IsUpdated = false };

            //外すのは、保存の直前に保存検索で読んだ「このレコードのファイル」に ID が一致するものだけ (クライアントの ID だけでは外さない)
            var detach = new List<string>();
            if (change is { Deletions.Count: > 0 })
            {
                var current = await _connection.ReadAttachedFilesAsync(new[] { id });
                if (current.TryGetValue(id, out var files)) detach = change.Deletions.Where(e => files.Any(f => f.Id == e)).ToList();
            }
            var additions = change?.Additions ?? new();
            var hasAttachmentWork = additions.Count != 0 || detach.Count != 0;

            if (body.IsEmpty)
            {
                //送る項目が無くても、行があるかは確かめる (行が無ければ false)。添付だけの変更でも、無いレコードのためにファイルを登録しない
                if (!hasOtherConditions && !await ExistsAsync(command)) return new ConnectorUpdateResult { IsUpdated = false };
                //変わった項目も明細の差も添付の変更も無ければ送らない
                if (!hasAttachmentWork) return new ConnectorUpdateResult { IsUpdated = true };
            }
            else if (!await _connection.UpdateRecordAsync(definition.Name, id, body.Json, body.Replace))
            {
                return new ConnectorUpdateResult { IsUpdated = false };
            }
            if (hasAttachmentWork) await ApplyAttachmentsAsync(definition.Name, id, additions, detach);
            return new ConnectorUpdateResult { IsUpdated = true };
        }

        public async Task<ConnectorDeleteResult> DeleteAsync(ConnectorDeleteCommand command)
        {
            var definition = GetWritable(GetDefinitions(), command.TableName);
            await _connection.DeleteRecordAsync(definition.Name, GetId(command.Key));
            return new ConnectorDeleteResult();
        }

        //書けるのはファイルにあるレコードだけ。明細の表は読むだけ (明細の行は親のレコードの明細の列で書く)
        static NetSuiteRecordDefinition GetWritable(Definitions definitions, string table)
        {
            var definition = definitions.Get(table);
            if (definition.IsQueryTable)
                throw new NetSuiteException($"'{definition.Name}' is a read-only table that is read only with SuiteQL (defined in the table definition file of the NetSuite data source).", NetSuiteErrorKind.NotSupported);
            if (definition.IsLineTable)
                throw new NetSuiteException($"'{definition.Name}' is a read-only table of the lines of sublist '{definition.LineSublist}' of record type '{definition.LineParent}'. " +
                    $"Write the lines through the sublist column of the '{definition.LineParent}' record.");
            return definition;
        }

        //Id のほかに条件 (楽観ロック・論理削除など) が付いた書き込みは、条件に合う行があるかを先に読んで確かめる。
        //確かめてから書くまでの間に別の更新が入ることは防げない (NetSuite の REST に条件つきの更新は無い)
        async Task<bool> ExistsAsync(ConnectorUpdateCommand command)
        {
            //条件の形は本体の約束に合わせる (and の直下に and を置かない・子 1 つなら包まない)。キーの値は null にならない
            var conditions = new List<ConnectorCondition>();
            foreach (var key in command.Key) conditions.Add(Equal(key));
            if (command.ExpectedVersion != null) conditions.Add(Equal(command.ExpectedVersion));
            if (command.Where is ConnectorAndCondition and) conditions.AddRange(and.Conditions);
            else if (command.Where != null) conditions.Add(command.Where);
            return 0 < await CountAsync(new ConnectorRowSource { TableName = command.TableName, Where = conditions.Count == 1 ? conditions[0] : new ConnectorAndCondition { Conditions = conditions } });
        }

        //値が null なら「列が空」(楽観ロックの版)
        static ConnectorCondition Equal(ConnectorColumnValue value)
            => value.Value == null
                ? new ConnectorIsNullCondition { Column = new ConnectorColumnRef { Name = value.ColumnName } }
                : new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = value.ColumnName }, Comparison = ConnectorComparison.Equal, Value = value.Value };

        static string GetId(List<ConnectorColumnValue> key)
        {
            if (key.Count != 1 || !string.Equals(key[0].ColumnName, "id", StringComparison.OrdinalIgnoreCase))
                throw new NetSuiteException("A record of a NetSuite data source can only be written by its internal ID (bind the Id field to the column 'id').");
            var id = Convert.ToString(key[0].Value, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(id)) throw new NetSuiteException("The internal ID of the NetSuite record to write is missing.");
            return id;
        }

        //添付の列の変更 (書き込みの値に添付の列があれば)。足すファイルがあるのに保存先のフォルダが設定されていなければ、何も書く前にエラー
        NetSuiteAttachments.Change? GetAttachmentChange(NetSuiteRecordDefinition definition, List<(string Column, object? Value)> values)
        {
            NetSuiteAttachments.Change? change = null;
            foreach (var (column, value) in values)
            {
                var field = definition.FindByColumn(column);
                if (field?.Kind != NetSuiteFieldKind.Attachments) continue;
                change = NetSuiteAttachments.ParseChange(definition.Name, field.Column, value);
            }
            if (change is { Additions.Count: > 0 } && string.IsNullOrEmpty(_connection.Settings.AttachmentFolderId))
                throw new NetSuiteException($"Files cannot be added to NetSuite record type '{definition.Name}' because {nameof(NetSuiteConnectionSettings.AttachmentFolderId)} " +
                    $"(the File Cabinet folder for added files) is not set in the connection string of NetSuite data source '{_connection.Settings.Name}'.");
            return change;
        }

        /// <summary>
        /// 保存済みのレコードに、ファイルを 1 つずつ登録して添付し (POST document/v1/file/ → !attach)、そのあと外す (!detach)。
        /// 書き込みはやり直さない。途中で失敗したら、どこまで済んだか (レコードの ID・登録したが添付できなかったファイルの ID) を入れたエラーにする。登録したファイルは消さない。
        /// NetSuiteException 以外の例外も、結果不明 (WriteResultUnknown) として同じエラーに包む (レコードは保存済みなので、素の例外にすると作成が保存し直しで二重になる)。
        /// </summary>
        async Task ApplyAttachmentsAsync(string table, string recordId, IReadOnlyList<NetSuiteAttachments.Addition> additions, IReadOnlyList<string> detach)
        {
            var attached = new List<string>();
            for (var i = 0; i < additions.Count; i++)
            {
                var addition = additions[i];
                string fileId;
                try
                {
                    fileId = await _connection.UploadFileAsync(_connection.Settings.AttachmentFolderId, addition.Name, addition.ContentType, addition.Content);
                }
                catch (Exception ex)
                {
                    var e = AsNetSuiteException(ex);
                    var step = e.Kind == NetSuiteErrorKind.WriteResultUnknown
                        ? $"whether the file '{addition.Name}' was registered in the File Cabinet is unknown (check the File Cabinet before adding it again)"
                        : $"the file '{addition.Name}' could not be registered in the File Cabinet";
                    throw AttachmentFailed(e, table, recordId, step, attached, additions.Count - i - 1, detach.Count, Array.Empty<string>());
                }
                try
                {
                    await _connection.AttachFileAsync(table, recordId, fileId);
                }
                catch (Exception ex)
                {
                    var e = AsNetSuiteException(ex);
                    var step = e.Kind == NetSuiteErrorKind.WriteResultUnknown
                        ? $"the file '{addition.Name}' was registered in the File Cabinet (file ID: {fileId}) but whether it was attached is unknown"
                        : $"the file '{addition.Name}' was registered in the File Cabinet (file ID: {fileId}) but could not be attached";
                    throw AttachmentFailed(e, table, recordId, step, attached, additions.Count - i - 1, detach.Count, new[] { fileId });
                }
                attached.Add(fileId);
            }
            for (var i = 0; i < detach.Count; i++)
            {
                try
                {
                    await _connection.DetachFileAsync(table, recordId, detach[i]);
                }
                catch (Exception ex)
                {
                    var e = AsNetSuiteException(ex);
                    var step = e.Kind == NetSuiteErrorKind.WriteResultUnknown
                        ? $"whether the file {detach[i]} was detached is unknown"
                        : $"the file {detach[i]} could not be detached";
                    throw AttachmentFailed(e, table, recordId, step, attached, 0, detach.Count - i - 1, Array.Empty<string>());
                }
            }
        }

        //添付の処理の途中の NetSuiteException 以外の例外 (取り消し・ヘッダーの組み立てなど) は、送ったかどうか分からないので結果不明として扱う
        static NetSuiteException AsNetSuiteException(Exception e)
            => e as NetSuiteException ?? new NetSuiteException($"The request to NetSuite failed and whether it was processed is unknown ({e.GetType().Name}: {e.Message})", NetSuiteErrorKind.WriteResultUnknown, e);

        static NetSuiteException AttachmentFailed(NetSuiteException e, string table, string recordId, string step, List<string> attached, int unsentAdditions, int unsentDetaches, IReadOnlyList<string> unattached)
        {
            var message = $"The NetSuite record '{table}' (internal ID: {recordId}) was saved, but {step}: {e.Message}";
            if (attached.Count != 0) message += $" Files attached before the error: {string.Join(", ", attached)}.";
            if (unsentAdditions != 0) message += $" {unsentAdditions} more file(s) to add were not sent.";
            if (unsentDetaches != 0) message += $" {unsentDetaches} file(s) to detach were not detached.";
            return new NetSuiteException(message, e, recordId, unattached);
        }

        class RecordBody
        {
            public byte[] Json { get; set; } = Array.Empty<byte>();
            /// <summary>要求に無い行を消す明細 (?replace=)。</summary>
            public List<string> Replace { get; } = new();
            /// <summary>送る項目が 1 つも無い。</summary>
            public bool IsEmpty { get; set; }
        }

        /// <summary>
        /// 要求の本文。明細の列は、作成なら行を全部、更新 (<paramref name="updateId"/> あり) なら今の明細と比べた差だけにする。
        /// 更新でレコードが無ければ null。
        /// </summary>
        async Task<RecordBody?> CreateRecordBodyAsync(NetSuiteRecordDefinition definition, List<(string Column, object? Value)> values, string? updateId)
        {
            var table = definition.Name;
            var fields = new List<(NetSuiteFieldDefinition Field, object? Value)>();
            foreach (var (column, value) in values)
            {
                var field = definition.FindByColumn(column);
                if (field == null) throw new NetSuiteException($"Record type '{table}' has no field '{column}'.");
                if (field.Column == "id") throw new NetSuiteException("The internal ID of a NetSuite record is assigned by NetSuite and cannot be written.");
                //添付は本文に入れない (レコードの保存の後で、ファイルの登録と添付にする)
                if (field.Kind == NetSuiteFieldKind.Attachments) continue;
                if (field.IsReadOnly)
                {
                    //作成では、NetSuite が自分で決める項目 (メタデータで読み取り専用) の値は送らない
                    //(レコードのコピーは、これらを表示しているフィールドの値も写して作成に乗せる)。更新の対象に入っていたら送る前にエラー
                    if (updateId == null) continue;
                    throw ReadOnlyField(table, field.RestName);
                }
                fields.Add((field, value));
            }

            //更新の明細は今の明細との差にする (同じ項目を同時に変えたときは後から保存したほうが残る。ほかで足された行は残し、ほかで消された行を変えようとしたらエラー)
            JsonDocument? current = null;
            if (updateId != null && fields.Any(e => e.Field.Kind == NetSuiteFieldKind.Sublist))
            {
                current = await _connection.GetRecordAsync(table, updateId);
                if (current == null) return null;
            }
            using (current)
            {
                var body = new RecordBody();
                var count = 0;
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    foreach (var (field, value) in fields)
                    {
                        if (field.Kind == NetSuiteFieldKind.Sublist)
                        {
                            var rows = NetSuiteSublistJson.ParseColumnValue(field, value);
                            if (current == null)
                            {
                                //空の明細は項目ごと送らない
                                if (rows.Count == 0) continue;
                                writer.WritePropertyName(field.RestName);
                                NetSuiteSublistJson.CreateInsertItems(field, rows).WriteTo(writer);
                            }
                            else
                            {
                                var (items, replace) = NetSuiteSublistJson.CreateUpdateItems(table, field, rows, current.RootElement);
                                if (items == null) continue;
                                writer.WritePropertyName(field.RestName);
                                items.WriteTo(writer);
                                if (replace) body.Replace.Add(field.RestName);
                            }
                            count++;
                            continue;
                        }
                        writer.WritePropertyName(field.RestName);
                        WriteValue(writer, field, value);
                        count++;
                    }
                    writer.WriteEndObject();
                }
                body.Json = stream.ToArray();
                body.IsEmpty = count == 0;
                return body;
            }
        }

        internal static NetSuiteException ReadOnlyField(string table, string field)
            => new($"Field '{field}' of NetSuite record type '{table}' is read-only and cannot be written.", NetSuiteErrorKind.InvalidRequest);

        static void WriteValue(Utf8JsonWriter writer, NetSuiteFieldDefinition field, object? value)
        {
            if (value == null || value is DBNull)
            {
                writer.WriteNullValue();
                return;
            }
            switch (field.Kind)
            {
                case NetSuiteFieldKind.Boolean:
                    writer.WriteBooleanValue(value switch
                    {
                        bool b => b,
                        string s => s == "T" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1",
                        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0,
                    });
                    break;
                case NetSuiteFieldKind.Integer:
                    writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                    break;
                case NetSuiteFieldKind.Number:
                    writer.WriteNumberValue(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                    break;
                case NetSuiteFieldKind.Date:
                    //日付だけの項目は時刻帯で動かさない
                    writer.WriteStringValue(value switch
                    {
                        DateOnly date => date.ToString(SuiteQl.DateFormatNet, CultureInfo.InvariantCulture),
                        DateTime dateTime => dateTime.ToString(SuiteQl.DateFormatNet, CultureInfo.InvariantCulture),
                        DateTimeOffset offset => offset.ToString(SuiteQl.DateFormatNet, CultureInfo.InvariantCulture),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case NetSuiteFieldKind.DateTime:
                    //日時は UTC の瞬間として送る (時刻帯の無い値は UTC として扱う = DateTimeField の SaveAsUtc)
                    writer.WriteStringValue(value switch
                    {
                        DateTime dateTime => SuiteQl.ToUtc(dateTime).ToString(SuiteQl.RestDateTimeFormatNet, CultureInfo.InvariantCulture),
                        DateTimeOffset offset => offset.UtcDateTime.ToString(SuiteQl.RestDateTimeFormatNet, CultureInfo.InvariantCulture),
                        DateOnly date => date.ToString(SuiteQl.DateFormatNet, CultureInfo.InvariantCulture) + "T00:00:00Z",
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case NetSuiteFieldKind.Reference:
                    {
                        var id = Convert.ToString(value, CultureInfo.InvariantCulture);
                        if (string.IsNullOrEmpty(id))
                        {
                            writer.WriteNullValue();
                            break;
                        }
                        writer.WriteStartObject();
                        writer.WriteString("id", id);
                        writer.WriteEndObject();
                        break;
                    }
                default:
                    writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }
    }
}
