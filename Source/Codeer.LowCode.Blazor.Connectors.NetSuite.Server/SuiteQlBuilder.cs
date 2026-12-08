using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>集計の文 (行・条件に合った行の数・グループの数)。3 つとも同じパラメータ。</summary>
    class SuiteQlAggregate
    {
        /// <summary>集計の行。列は軸 g0.. (と並び用の z0.. / r0..) / 値 m0.. (本体が足した表示名の Min を含む) / グループの行の数 n。</summary>
        public SuiteQlSelect Select { get; init; } = new();
        public string CountSql { get; init; } = string.Empty;
        /// <summary>グループの総数 (上限を当てる前)。軸が無ければ null。</summary>
        public string? GroupCountSql { get; init; }
    }

    /// <summary>
    /// 本体の問い合わせ (<see cref="ConnectorSelectQuery"/> / <see cref="ConnectorAggregateQuery"/>) を SuiteQL の文にする。
    /// 読む表は定義 (メタ情報のファイル) にあるものだけ。列は 別名.列 で書き、値が REST と同じ意味になる式にする:
    /// 日時の列は SYS_EXTRACT_UTC (UTC に直す。値・列との比較・空の判定・In・並び・結合は生の列)・符号が逆の列は (- 列)。取引のレコードと明細の表は transaction / transactionline の派生表にする。
    /// </summary>
    class SuiteQlBuilder
    {
        readonly Func<string, NetSuiteRecordDefinition> _getDefinition;
        readonly List<SuiteQlSourceColumn> _sourceColumns = new();
        int _aliasCount;

        SuiteQlBuilder(Func<string, NetSuiteRecordDefinition> getDefinition) => _getDefinition = getDefinition;

        //問い合わせ 1 つの階層 (主の表と結合)。exists の中は外側の階層を持つ
        sealed class Scope
        {
            public string Table { get; init; } = string.Empty;
            public string Alias { get; init; } = string.Empty;
            public List<(ConnectorJoin Join, string Alias)> Joins { get; } = new();
            /// <summary>別名ごとの、文の中で使う列 (派生表に並べる列)。</summary>
            public Dictionary<string, List<string>> Used { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Scope? Outer { get; init; }
        }

        // ---------------------------------------------------------------- 読み出し

        /// <param name="getDefinition">表 (レコード・明細の表) の定義。無い表はエラーにする。</param>
        internal static SuiteQlSelect Select(ConnectorSelectQuery query, Func<string, NetSuiteRecordDefinition> getDefinition)
        {
            var builder = new SuiteQlBuilder(getDefinition);
            var scope = builder.CreateScope(query.Source, null);
            var parameters = new List<string>();
            var where = query.Source.Where == null ? string.Empty : " where " + builder.Condition(scope, query.Source.Where, parameters);

            var items = new List<string>();
            var columns = new List<SuiteQlResultColumn>();
            var sublists = new List<SuiteQlResultColumn>();
            var attachments = new List<SuiteQlResultColumn>();
            var restColumns = new List<SuiteQlResultColumn>();
            var idSourceName = string.Empty;
            for (var i = 0; i < query.Columns.Count; i++)
            {
                var column = query.Columns[i];
                var (alias, table, field) = builder.Resolve(scope, column, allowSublist: true);
                var isMain = column.JoinId == null;
                if (field.Kind is NetSuiteFieldKind.Sublist or NetSuiteFieldKind.Attachments)
                {
                    //明細は行ごとに REST で、添付は読んだ行の internal ID で保存検索に引き当てて読む。読めるのは主表のものだけ
                    if (!isMain) throw SublistNotSupported(table, field);
                    (field.Kind == NetSuiteFieldKind.Sublist ? sublists : attachments).Add(new SuiteQlResultColumn { Index = i, Kind = field.Kind, Sublist = field });
                    continue;
                }
                if (!field.IsInSuiteQl)
                {
                    //SuiteQL に列が無い項目は、行ごとに REST で読む。読めるのは主表のものだけ
                    if (!isMain) throw RestOnlyNotSupported(table, field);
                    restColumns.Add(new SuiteQlResultColumn { Index = i, Kind = field.Kind, RestField = field });
                    continue;
                }
                //結果は名前をキーに返るので、列の番号の別名 (c0, c1, ...) で読んで番号で行に置く
                var source = "c" + i.ToString(CultureInfo.InvariantCulture);
                if (isMain && field.Column == "id" && idSourceName.Length == 0) idSourceName = source;
                items.Add($"{ToText(builder.Expression(alias, table, field), field.Kind)} as {source}");
                columns.Add(new SuiteQlResultColumn { Index = i, SourceName = source, Kind = field.Kind });
            }
            //明細・REST で読む項目・添付を読むには行の internal ID が要る。読む列に無ければ足す (結果としては返さない)
            if ((sublists.Count != 0 || attachments.Count != 0 || restColumns.Count != 0) && idSourceName.Length == 0)
            {
                idSourceName = "nsxid";
                builder.Use(scope, scope.Alias, scope.Table, "id");
                items.Add($"{scope.Alias}.id as {idSourceName}");
            }
            if (items.Count == 0) items.Add("1 as nsx0");

            //何回かに分けて読んでも順序が変わらないよう、並びの最後に行を一意に指す列 (internal ID・明細の表は uniquekey) を足す
            var orders = query.OrderBy.Select(e => builder.ComparableExpression(scope, e.Column) + (e.IsDescending ? " desc" : string.Empty)).ToList();
            var definition = getDefinition(query.Source.TableName);
            if (definition.FindByColumn(definition.KeyColumn) != null &&
                !query.OrderBy.Any(e => e.Column.JoinId == null && string.Equals(e.Column.Name, definition.KeyColumn, StringComparison.OrdinalIgnoreCase)))
            {
                builder.Use(scope, scope.Alias, scope.Table, definition.KeyColumn);
                orders.Add($"{scope.Alias}.{definition.KeyColumn}");
            }
            var orderBy = orders.Count == 0 ? string.Empty : " order by " + string.Join(", ", orders);

            return new SuiteQlSelect
            {
                Sql = $"select {string.Join(", ", items)} from {builder.From(scope)}{where}{orderBy}",
                Parameters = parameters,
                Limit = query.Limit,
                Offset = query.Offset,
                ColumnCount = query.Columns.Count,
                Columns = columns,
                Sublists = sublists,
                RestColumns = restColumns,
                Attachments = attachments,
                //REST で使うのでメタ情報の名前 (来た名前は大文字・小文字が違うことがある)
                Table = definition.Name,
                IdSourceName = idSourceName,
                SourceColumns = builder._sourceColumns,
            };
        }

        /// <summary>条件に合う行の数 (列 cnt)。</summary>
        internal static SuiteQlSelect Count(ConnectorRowSource source, Func<string, NetSuiteRecordDefinition> getDefinition)
        {
            var builder = new SuiteQlBuilder(getDefinition);
            var scope = builder.CreateScope(source, null);
            var parameters = new List<string>();
            var where = source.Where == null ? string.Empty : " where " + builder.Condition(scope, source.Where, parameters);
            return new SuiteQlSelect
            {
                Sql = $"select count(*) as cnt from {builder.From(scope)}{where}",
                Parameters = parameters,
                Columns = { CountColumn },
                Table = getDefinition(source.TableName).Name,
                SourceColumns = builder._sourceColumns,
            };
        }

        internal static SuiteQlResultColumn CountColumn { get; } = new() { SourceName = "cnt", IsNumericExpression = true };

        // ---------------------------------------------------------------- 集計

        internal static SuiteQlAggregate Aggregate(ConnectorAggregateQuery query, Func<string, NetSuiteRecordDefinition> getDefinition)
        {
            var builder = new SuiteQlBuilder(getDefinition);
            var parameters = new List<string>();
            var parts = builder.BuildAggregate(query, false, parameters);
            return new SuiteQlAggregate
            {
                Select = new SuiteQlSelect
                {
                    Sql = parts.Sql,
                    Parameters = parameters,
                    Limit = query.Limit,
                    Columns = parts.Columns,
                    Table = getDefinition(query.Source.TableName).Name,
                    SourceColumns = builder._sourceColumns,
                },
                CountSql = parts.CountSql,
                GroupCountSql = parts.GroupCountSql,
            };
        }

        sealed class AggregateParts
        {
            public string Sql { get; init; } = string.Empty;
            public string CountSql { get; init; } = string.Empty;
            public string? GroupCountSql { get; init; }
            public List<SuiteQlResultColumn> Columns { get; init; } = new();
        }

        //軸の式 (区切りがあれば丸めたもの)
        string GroupExpression(Scope scope, ConnectorAggregateGroup group)
        {
            var (alias, table, field) = Resolve(scope, group.Column);
            if (field.IsLongText) throw LongTextNotSupported(table, field, "grouping");
            var expression = Expression(alias, table, field);
            return group.Bucket is { } bucket ? Bucket(expression, bucket, group.FiscalYearStartMonth, group.UtcOffsetMinutes) : expression;
        }

        /// <param name="asSubquery">行を選ぶ集計として結合する文 (軸は式のまま返す・上限は ROW_NUMBER)。</param>
        AggregateParts BuildAggregate(ConnectorAggregateQuery query, bool asSubquery, List<string> parameters)
        {
            var scope = CreateScope(query.Source, null);
            var items = new List<string>();
            //select の項目の式 (別名を付ける前)。行を選ぶ集計の上限で、並びを項目の番号でなく式で書くのに使う
            var itemExpressions = new List<string>();
            var columns = new List<SuiteQlResultColumn>();
            var groupBy = new List<string>();
            //並びに使う項目の番号 (SuiteQL は集計の式の項目での並びを別名でも式でも受け付けないが、項目の番号は受け付ける)
            var groupOrdinals = new List<(int Null, int Value)>();
            //候補の順の並び (ConnectorGroupListOrder) の項目の番号
            var rankOrdinals = new Dictionary<ConnectorGroupListOrder, int>();
            var measureOrdinals = new List<int>();
            var measureExpressions = new List<string>();

            int Add(string expression, string name, NetSuiteFieldKind? kind, bool isNumeric = false)
            {
                items.Add($"{(asSubquery ? expression : ToText(expression, kind))} as {name}");
                itemExpressions.Add(expression);
                columns.Add(new SuiteQlResultColumn { SourceName = name, Kind = kind, IsNumericExpression = isNumeric });
                return items.Count;
            }

            for (var i = 0; i < query.Groups.Count; i++)
            {
                var group = query.Groups[i];
                var (_, _, field) = Resolve(scope, group.Column);
                var expression = GroupExpression(scope, group);
                //丸めた結果は時刻まで持つことがある (時間単位) ので、日付の項目でも日時として受け取る
                var kind = group.Bucket != null ? NetSuiteFieldKind.DateTime : field.Kind;
                var index = i.ToString(CultureInfo.InvariantCulture);
                var value = Add(expression, "g" + index, kind);
                groupBy.Add(expression);
                //空の値を最後に並べる印
                var nullFlag = $"case when {expression} is null then 1 else 0 end";
                var nullOrdinal = Add(nullFlag, "z" + index, null, true);
                groupBy.Add(nullFlag);
                //候補の順: 並びに無い値は候補の数 (どれよりも後ろ)。候補は軸の列の型の値で、空では来ない
                var lists = query.OrderBy.OfType<ConnectorGroupListOrder>().Where(e => e.GroupIndex == i).ToList();
                for (var k = 0; k < lists.Count; k++)
                {
                    var codes = lists[k].Values;
                    //case 式 when 値 の形は、数の列と文字の値の比べで SuiteQL が断る (実物で 400)。= で比べる形にする。
                    //項目と group by に同じ式が 2 度出るので、値は ? でなく文字のまま書く
                    var rank = $"case {string.Join(" ", codes.Select((code, n) => $"when {expression} = {RankLiteral(code)} then {n.ToString(CultureInfo.InvariantCulture)}"))} else {codes.Count.ToString(CultureInfo.InvariantCulture)} end";
                    rankOrdinals[lists[k]] = Add(rank, "r" + index + (k == 0 ? string.Empty : "_" + k.ToString(CultureInfo.InvariantCulture)), null, true);
                    groupBy.Add(rank);
                }
                groupOrdinals.Add((nullOrdinal, value));
            }

            for (var i = 0; i < query.Measures.Count; i++)
            {
                var measure = query.Measures[i];
                string expression;
                NetSuiteFieldKind? kind = null;
                if (measure.Column == null)
                {
                    expression = "count(*)";
                }
                else
                {
                    var (alias, table, field) = Resolve(scope, measure.Column);
                    if (field.IsLongText) throw LongTextNotSupported(table, field, "an aggregate function");
                    var column = Expression(alias, table, field);
                    expression = measure.Function switch
                    {
                        AggregateFunction.CountDistinct => $"count(distinct {column})",
                        AggregateFunction.Sum => $"sum({column})",
                        AggregateFunction.Avg => $"avg({column})",
                        AggregateFunction.Min => $"min({column})",
                        _ => $"max({column})",
                    };
                    if (measure.Function is AggregateFunction.Min or AggregateFunction.Max) kind = field.Kind;
                }
                measureExpressions.Add(expression);
                measureOrdinals.Add(Add(expression, "m" + i.ToString(CultureInfo.InvariantCulture), kind, kind == null));
            }
            //軸の表示名 (軸の値が同じ行では同じ値なので、その列の min)。表示名の列の無い軸は 0
            var displayOrdinals = new List<int>();
            for (var i = 0; i < query.Groups.Count; i++)
            {
                if (query.Groups[i].DisplayColumn is not { } displayColumn)
                {
                    displayOrdinals.Add(0);
                    continue;
                }
                var (alias, table, field) = Resolve(scope, displayColumn);
                if (field.IsLongText) throw LongTextNotSupported(table, field, "an aggregate function");
                displayOrdinals.Add(Add($"min({Expression(alias, table, field)})", "d" + i.ToString(CultureInfo.InvariantCulture), field.Kind));
            }
            Add("count(*)", "n", null, true);

            //行を選ぶ集計: その文を派生表にして、軸の値の組が一致する行だけと結合する (空の値は空の値と一致)
            var withinJoin = string.Empty;
            if (query.WithinGroupsOf != null)
            {
                var within = BuildAggregate(query.WithinGroupsOf, true, parameters);
                var withinAlias = NewAlias();
                //行を選ぶ集計の軸を、この集計の行の上で求めて突き合わせる
                var on = query.WithinGroupsOf.Groups.Select((group, k) =>
                {
                    var expression = GroupExpression(scope, group);
                    var key = $"{withinAlias}.g{k.ToString(CultureInfo.InvariantCulture)}";
                    return $"({expression} = {key} or ({expression} is null and {key} is null))";
                }).ToList();
                withinJoin = $" inner join ({within.Sql}) {withinAlias} on {(on.Count == 0 ? "1=1" : string.Join(" and ", on))}";
            }

            var where = query.Source.Where == null ? string.Empty : " where " + Condition(scope, query.Source.Where, parameters);

            var having = query.Having.Count == 0 ? string.Empty : " having " + string.Join(" and ", query.Having.Select(e =>
            {
                if (e.MeasureIndex < 0 || measureExpressions.Count <= e.MeasureIndex) throw new NetSuiteException("The aggregate condition refers to a value that does not exist.");
                //値は数のリテラル (数だけなので安全)
                return $"{measureExpressions[e.MeasureIndex]} {Operator(e.Comparison)} {e.Value.ToString(CultureInfo.InvariantCulture)}";
            }));

            var orders = new List<string>();
            var orderExpressions = new List<string>();
            //並びは本体が段に分けて渡すので、順に select の列の番号で並べる
            int GroupOrdinal(int index, Func<(int Null, int Value), int> select)
            {
                if (index < 0 || groupOrdinals.Count <= index) throw new NetSuiteException("The aggregate sort refers to a group that does not exist.");
                return select(groupOrdinals[index]);
            }
            foreach (var order in query.OrderBy)
            {
                var (ordinal, isDescending) = order switch
                {
                    ConnectorMeasureOrder measure => (measure.MeasureIndex < 0 || measureOrdinals.Count <= measure.MeasureIndex
                        ? throw new NetSuiteException("The aggregate sort refers to a value that does not exist.")
                        : measureOrdinals[measure.MeasureIndex], measure.IsDescending),
                    ConnectorGroupValueOrder value => (GroupOrdinal(value.GroupIndex, g => g.Value), value.IsDescending),
                    ConnectorGroupDisplayOrder display => (GroupOrdinal(display.GroupIndex, _ => displayOrdinals[display.GroupIndex]) is var d and not 0
                        ? d : throw new NetSuiteException("The aggregate sort refers to a display column that does not exist."), display.IsDescending),
                    //空の印 (空なら 1) の昇順 = 空の行が後ろ
                    ConnectorGroupEmptyLastOrder empty => (GroupOrdinal(empty.GroupIndex, g => g.Null), false),
                    ConnectorGroupListOrder list => (GroupOrdinal(list.GroupIndex, _ => rankOrdinals[list]), list.IsDescending),
                    _ => throw new NetSuiteException($"This aggregate sort is not supported for a NetSuite data source ({order.GetType().Name})."),
                };
                orders.Add(ordinal.ToString(CultureInfo.InvariantCulture) + (isDescending ? " desc" : string.Empty));
                orderExpressions.Add(itemExpressions[ordinal - 1] + (isDescending ? " desc" : string.Empty));
            }
            //派生表の中には order by を書かない (SuiteQL が断る。実物で 400)
            var orderBy = orders.Count == 0 || asSubquery ? string.Empty : " order by " + string.Join(", ", orders);

            var from = From(scope) + withinJoin;
            var groupByText = groupBy.Count == 0 ? string.Empty : " group by " + string.Join(", ", groupBy);
            var sql = $"select {string.Join(", ", items)} from {from}{where}{groupByText}{having}{orderBy}";
            //行を選ぶ集計の上限は、派生表の中なので並びの順番 (ROW_NUMBER) で絞る。
            //派生表の中の order by と、それを ROWNUM で絞る形は SuiteQL が断る (実物で 400)。分析関数の OVER (ORDER BY ...) は受け付ける
            if (asSubquery && query.Limit is int limit)
            {
                var over = orderExpressions.Count != 0 ? string.Join(", ", orderExpressions) : itemExpressions[0];
                sql = $"select {string.Join(", ", columns.Select(e => "nsw." + e.SourceName))} from (select {string.Join(", ", items)}, ROW_NUMBER() OVER (ORDER BY {over}) as nsrn" +
                    $" from {from}{where}{groupByText}{having}) nsw where nsw.nsrn <= {limit.ToString(CultureInfo.InvariantCulture)}";
            }
            return new AggregateParts
            {
                Sql = sql,
                CountSql = $"select count(*) as cnt from {from}{where}",
                GroupCountSql = groupBy.Count == 0 ? null : $"select count(*) as cnt from (select 1 as c from {from}{where}{groupByText}{having}) nsagg",
                Columns = columns,
            };
        }

        //日付・日時を区切る式 (区切りの始まり)。年と四半期は年度の始まりの月で切る。週は月曜始まり。時差は丸める前に足す (日時に日数を足す)
        static string Bucket(string column, DateBucket bucket, int fiscalYearStartMonth, int shiftMinutes)
        {
            var fs = Math.Clamp(fiscalYearStartMonth, 1, 12) - 1;
            var c = shiftMinutes == 0 ? column : $"({column} + (({shiftMinutes.ToString(CultureInfo.InvariantCulture)}) / 1440))";
            var s = fs == 0 ? c : $"ADD_MONTHS({c}, -{fs.ToString(CultureInfo.InvariantCulture)})";
            string Back(string e) => fs == 0 ? e : $"ADD_MONTHS({e}, {fs.ToString(CultureInfo.InvariantCulture)})";
            return bucket switch
            {
                DateBucket.Hour => $"TRUNC({c}, 'HH')",
                DateBucket.Day => $"TRUNC({c})",
                DateBucket.Week => $"TRUNC({c}, 'IW')",
                DateBucket.Month => $"TRUNC({c}, 'MM')",
                DateBucket.Quarter => Back($"TRUNC({s}, 'Q')"),
                DateBucket.Year => Back($"TRUNC({s}, 'YYYY')"),
                _ => c,
            };
        }

        // ---------------------------------------------------------------- 条件

        string Condition(Scope scope, ConnectorCondition condition, List<string> parameters)
        {
            switch (condition)
            {
                //否定は本体が葉まで畳んで渡す (not の節は来ない)。and / or の子は空にならない
                case ConnectorAndCondition and:
                    return string.Join(" and ", and.Conditions.Select(e => "(" + Condition(scope, e, parameters) + ")"));
                case ConnectorOrCondition or:
                    return string.Join(" or ", or.Conditions.Select(e => "(" + Condition(scope, e, parameters) + ")"));
                //Where の根にだけ来る
                case ConnectorNoRowsCondition:
                    return "1=0";
                //比較・In・部分一致は列が空の行に合わない (否定でも)。SuiteQL でも空との比較は偽になるのでそのまま書く
                case ConnectorCompareCondition compare:
                    {
                        var (alias, table, field) = Resolve(scope, compare.Column);
                        if (field.IsLongText)
                        {
                            //長い文字の列は = / <> を SuiteQL が断るので、同じ意味の like (% と _ を逃がした全体の一致) で書く。大小は書けない
                            if (compare.Comparison is not (ConnectorComparison.Equal or ConnectorComparison.NotEqual)) throw LongTextNotSupported(table, field, "a greater-than / less-than comparison");
                            return LikeExact(Expression(alias, table, field), compare.Value, compare.Comparison == ConnectorComparison.NotEqual, parameters);
                        }
                        return $"{ComparableExpression(alias, table, field)} {Operator(compare.Comparison)} {ValueToSql(field, compare.Value, parameters)}";
                    }
                case ConnectorIsNullCondition isNull:
                    return $"{ComparableExpression(scope, isNull.Column)} {(isNull.IsNot ? "is not null" : "is null")}";
                case ConnectorInCondition @in:
                    {
                        var (alias, table, field) = Resolve(scope, @in.Column);
                        if (field.IsLongText)
                        {
                            //in → どれかに一致 / not in → どれにも一致しない (列が空の行は in と同じくどちらにも合わない)。値は 1 つ以上で来る
                            var expression = Expression(alias, table, field);
                            return "(" + string.Join(@in.IsNot ? " and " : " or ", @in.Values.Select(e => LikeExact(expression, e, @in.IsNot, parameters))) + ")";
                        }
                        var values = @in.Values.Select(e => ValueToSql(field, e, parameters)).ToList();
                        return $"{ComparableExpression(alias, table, field)} {(@in.IsNot ? "not in" : "in")} ({string.Join(", ", values)})";
                    }
                case ConnectorContainsCondition contains:
                    {
                        var expression = ColumnExpression(scope, contains.Column);
                        //% と _ は普通の文字 (\ で逃がす)
                        parameters.Add("%" + EscapeLike(contains.Text) + "%");
                        return $"{expression} {(contains.IsNot ? "not like" : "like")} ? escape '\\'";
                    }
                case ConnectorOuterColumnCondition outer:
                    {
                        if (scope.Outer == null) throw new NetSuiteException("A condition refers to an outer query that does not exist.");
                        ThrowIfLongText(scope, outer.Column, "a comparison with another column");
                        ThrowIfLongText(scope.Outer, outer.OuterColumn, "a comparison with another column");
                        //列どうしの比較も生の列 (日時の SYS_EXTRACT_UTC どうしの比較は SuiteQL が断る。実物で 400)
                        return $"{ComparableExpression(scope, outer.Column)} {Operator(outer.Comparison)} {ComparableExpression(scope.Outer, outer.OuterColumn)}";
                    }
                case ConnectorExistsCondition exists:
                    {
                        var inner = CreateScope(exists.Source, scope);
                        var where = exists.Source.Where == null ? string.Empty : " where " + Condition(inner, exists.Source.Where, parameters);
                        return $"{(exists.IsNot ? "not " : string.Empty)}exists (select 1 from {From(inner)}{where})";
                    }
            }
            throw new NetSuiteException($"This search condition is not supported for a NetSuite data source ({condition.GetType().Name}).");
        }

        //値・列との比較・In・空の判定・並び・結合に使う式。日時の列だけは生の列 (時刻帯つき) にして、値を UTC の時点にして比べる
        //(同じ列の SYS_EXTRACT_UTC が select と where の両方にあると SuiteQL が断る。実物で 400。取引の派生表で確認)。
        //空の判定と並びも生の列で同じ意味 (空かどうか・時点の順は時刻帯で変わらない)
        string ComparableExpression(string alias, string table, NetSuiteFieldDefinition field)
            => field.Kind == NetSuiteFieldKind.DateTime ? $"{alias}.{field.Column}" : Expression(alias, table, field);

        string ComparableExpression(Scope scope, ConnectorColumnRef column)
        {
            var (alias, table, field) = Resolve(scope, column);
            return ComparableExpression(alias, table, field);
        }

        static string EscapeLike(string text) => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");

        //長い文字の列の、値との全体の一致 (= / <> の代わり)。値は文字で来る (列の型の値)
        static string LikeExact(string expression, object value, bool isNot, List<string> parameters)
        {
            parameters.Add(EscapeLike(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty));
            return $"{expression} {(isNot ? "not like" : "like")} ? escape '\\'";
        }

        void ThrowIfLongText(Scope scope, ConnectorColumnRef column, string usage)
        {
            var (_, table, field) = Resolve(scope, column);
            if (field.IsLongText) throw LongTextNotSupported(table, field, usage);
        }

        static NetSuiteException NotInSuiteQl(string table, NetSuiteFieldDefinition field)
            => new($"The field '{field.Column}' of the line table '{table}' exists in NetSuite but cannot be read with SuiteQL " +
                "(for example, a custom field that does not store its value). Remove it from the module.", NetSuiteErrorKind.NotSupported);

        static NetSuiteException RestOnlyNotSupported(string table, NetSuiteFieldDefinition field)
            => new($"The field '{field.Column}' of record type '{table}' has no SuiteQL column (for example, a calculated value or a custom field that does not store its value), " +
                "so it is read through REST. It can only be read as a column of the main record and saved. " +
                "It cannot be used in a search condition, a sort, an aggregate or through a link.", NetSuiteErrorKind.NotSupported);

        static NetSuiteException LongTextNotSupported(string table, NetSuiteFieldDefinition field, string usage)
            => new($"The field '{field.Column}' of record type '{table}' is a long text field, and NetSuite (SuiteQL) does not accept {usage} on it. " +
                "A long text field can be used in an equal / not equal / in condition, a partial match, an empty check and a sort.", NetSuiteErrorKind.NotSupported);

        //候補の順の値 (文字は引用符で囲む。数・真偽・日付は条件の値と同じ書き方)
        static string RankLiteral(object value)
        {
            var literal = SuiteQl.ValueToSql(value, new List<string>());
            return literal == "?" ? "'" + (Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Replace("'", "''") + "'" : literal;
        }

        static string ValueToSql(NetSuiteFieldDefinition field, object value, List<string> parameters)
        {
            if (field.Kind == NetSuiteFieldKind.DateTime && value is DateTime or DateTimeOffset)
            {
                var utc = value is DateTimeOffset offset ? offset.UtcDateTime : SuiteQl.ToUtc((DateTime)value);
                return $"FROM_TZ(TO_TIMESTAMP('{utc.ToString(SuiteQl.DateTimeFormatNet, CultureInfo.InvariantCulture)}', '{SuiteQl.DateTimeFormat}'), 'UTC')";
            }
            return SuiteQl.ValueToSql(value, parameters);
        }

        static string Operator(ConnectorComparison comparison) => comparison switch
        {
            ConnectorComparison.Equal => "=",
            ConnectorComparison.NotEqual => "<>",
            ConnectorComparison.LessThan => "<",
            ConnectorComparison.LessThanOrEqual => "<=",
            ConnectorComparison.GreaterThan => ">",
            _ => ">=",
        };

        // ---------------------------------------------------------------- 表と列

        string NewAlias() => "a" + (_aliasCount++).ToString(CultureInfo.InvariantCulture);

        Scope CreateScope(ConnectorRowSource source, Scope? outer)
        {
            CheckName(source.TableName);
            _getDefinition(source.TableName);
            var scope = new Scope { Table = source.TableName, Alias = NewAlias(), Outer = outer };
            foreach (var join in source.Joins)
            {
                CheckName(join.TableName);
                _getDefinition(join.TableName);
                scope.Joins.Add((join, NewAlias()));
            }
            return scope;
        }

        //列が属する表・別名とその項目。明細・添付の列は select で主表のものだけ (条件・並び・集計・結合には使えない)
        (string Alias, string Table, NetSuiteFieldDefinition Field) Resolve(Scope scope, ConnectorColumnRef column, bool allowSublist = false)
        {
            string alias, table;
            if (column.JoinId == null)
            {
                (alias, table) = (scope.Alias, scope.Table);
            }
            else
            {
                var join = scope.Joins.FirstOrDefault(e => e.Join.JoinId == column.JoinId);
                if (join.Join == null) throw new NetSuiteException($"The query refers to a joined record that does not exist ({column.JoinId}).");
                (alias, table) = (join.Alias, join.Join.TableName);
            }
            var field = _getDefinition(table).FindByColumn(column.Name) ?? throw new NetSuiteException($"Record type '{table}' has no field '{column.Name}'.");
            //メタ情報の更新のときに SuiteQL に列が無いと分かった項目。レコードの項目は主表の列として REST で読むだけ。明細の表の項目は読めない (表の列にしていない)
            if (!field.IsInSuiteQl)
            {
                if (_getDefinition(table).IsLineTable) throw NotInSuiteQl(table, field);
                if (!allowSublist) throw RestOnlyNotSupported(table, field);
                return (alias, table, field);
            }
            if (field.Kind is NetSuiteFieldKind.Sublist or NetSuiteFieldKind.Attachments)
            {
                //SuiteQL の列ではない (明細は REST、添付は保存検索で読む)
                if (!allowSublist) throw SublistNotSupported(table, field);
                return (alias, table, field);
            }
            Use(scope, alias, table, field.Column);
            return (alias, table, field);
        }

        string ColumnExpression(Scope scope, ConnectorColumnRef column)
        {
            var (alias, table, field) = Resolve(scope, column);
            return Expression(alias, table, field);
        }

        //列を、SuiteQL での値が REST と同じ意味になる式にする (select・部分一致・集計で使う。値・列との比較・空の判定・In・並び・結合は ComparableExpression):
        //・日時の列 → SYS_EXTRACT_UTC(別名.列)。SuiteQL の日時は連携用のユーザーの時刻帯で読み書きされるので、UTC に直してから TO_CHAR・丸めをする
        //・明細の表・取引のヘッダの符号が逆の列 → (- 別名.列)
        string Expression(string alias, string table, NetSuiteFieldDefinition field)
        {
            var column = $"{alias}.{field.Column}";
            if (field.Kind == NetSuiteFieldKind.DateTime) return $"SYS_EXTRACT_UTC({column})";
            var definition = _getDefinition(table);
            if (SuiteQl.IsReversedLineColumn(definition, field.Column) || SuiteQl.IsReversedHeaderColumn(definition, field.Column)) return $"(- {column})";
            return column;
        }

        //日付・日時は、アカウントの表示形式に左右されないよう決まった形の文字にして受け取る
        static string ToText(string expression, NetSuiteFieldKind? kind) => kind switch
        {
            NetSuiteFieldKind.Date => $"TO_CHAR({expression}, '{SuiteQl.DateFormat}')",
            NetSuiteFieldKind.DateTime => $"TO_CHAR({expression}, '{SuiteQl.DateTimeFormat}')",
            _ => expression,
        };

        void Use(Scope scope, string alias, string table, string column)
        {
            CheckName(column);
            if (!scope.Used.TryGetValue(alias, out var list)) scope.Used[alias] = list = new();
            if (!list.Contains(column)) list.Add(column);

            var definition = _getDefinition(table);
            var sqlTable = definition.GetSqlTable(column);
            var sqlColumn = definition.GetSqlColumn(column);
            if (!_sourceColumns.Any(e => e.SqlTable == sqlTable && e.SqlColumn == sqlColumn)) _sourceColumns.Add(new SuiteQlSourceColumn { Record = table, Column = column, SqlTable = sqlTable, SqlColumn = sqlColumn });
        }

        //from と結合。結合の条件の列も派生表に並べるので、先に条件を作ってから表を書く
        string From(Scope scope)
        {
            var ons = new List<string>();
            foreach (var (join, alias) in scope.Joins)
            {
                //結合の条件は比較なので生の列 (日時の SYS_EXTRACT_UTC どうしの比較は SuiteQL が断る)
                ThrowIfLongText(scope, join.FromColumn, "a comparison with another column");
                var source = ComparableExpression(scope, join.FromColumn);
                var destinationField = _getDefinition(join.TableName).FindByColumn(join.ToColumnName) ?? throw new NetSuiteException($"Record type '{join.TableName}' has no field '{join.ToColumnName}'.");
                if (!destinationField.IsInSuiteQl) throw RestOnlyNotSupported(join.TableName, destinationField);
                if (destinationField.IsLongText) throw LongTextNotSupported(join.TableName, destinationField, "a comparison with another column");
                Use(scope, alias, join.TableName, destinationField.Column);
                var destination = ComparableExpression(alias, join.TableName, destinationField);
                //数と文字の結合は両辺を文字にして比べる (本体が判定して渡す)
                if (join.CompareAsText)
                {
                    source = $"CAST({source} AS VARCHAR(255))";
                    destination = $"CAST({destination} AS VARCHAR(255))";
                }
                ons.Add($"{source}={destination}");
            }
            var sb = new StringBuilder(TableSource(scope, scope.Table, scope.Alias));
            for (var i = 0; i < scope.Joins.Count; i++)
            {
                var (join, alias) = scope.Joins[i];
                sb.Append($" left join {TableSource(scope, join.TableName, alias)} on {ons[i]}");
            }
            return sb.ToString();
        }

        //表。取引のレコードは (select <使う列> from transaction where type = '<種別>')、明細の表は transactionline の派生表にする。
        //列は文の中で使うものだけを並べる (select * の派生表は、実物で一部の列 (subsidiary・location) を外から読むと 500 になる。tl.* は外から集計すると 400 / 500)。
        //主の行が値を持つ列 (department・location) を使うときは、派生表の中で主の行を結合してそこから読む。
        //transaction での名前が違う列 (salesrep → employee) は、派生表の中で REST の項目の名前を付ける (外からはどの列も REST の項目の名前で読む)
        string TableSource(Scope scope, string table, string alias)
        {
            var definition = _getDefinition(table);
            var used = scope.Used.TryGetValue(alias, out var list) ? list.ToList() : new List<string>();
            if (definition.IsLineTable)
            {
                //種別は組み込みの対応表の値 (利用者の文字列ではない)
                var lineType = SuiteQl.GetTransactionType(definition.LineParent!)!;
                if (!used.Contains(definition.KeyColumn)) used.Insert(0, definition.KeyColumn);
                return $"(select {string.Join(", ", used.Select(e => "tl." + e))} from transactionline tl inner join transaction t on t.id = tl.transaction" +
                    $" where t.type = '{lineType}' and tl.mainline = 'F' and tl.taxline = 'F') {alias}";
            }
            var type = SuiteQl.GetTransactionType(table);
            if (type == null) return $"{table} {alias}";
            if (!used.Contains("id")) used.Insert(0, "id");
            var mainLineColumns = SuiteQl.GetMainLineColumns(table);
            var usesMainLine = mainLineColumns != null && used.Any(mainLineColumns.Contains);
            var select = string.Join(", ", used.Select(e => mainLineColumns?.Contains(e) == true ? "nsm." + e
                : definition.GetSqlColumn(e) is var sqlColumn && sqlColumn != e ? $"nsh.{sqlColumn} {e}" : "nsh." + e));
            var join = usesMainLine ? " inner join transactionline nsm on nsm.transaction = nsh.id and nsm.mainline = 'T'" : string.Empty;
            return $"(select {select} from transaction nsh{join} where nsh.type = '{type}') {alias}";
        }

        //名前は英数字と _ だけ (文に書くので)
        static void CheckName(string name)
        {
            if (!SuiteQl.IsIdentifier(name)) throw new NetSuiteException($"'{name}' cannot be used as a name for a NetSuite data source.");
        }

        static NetSuiteException SublistNotSupported(string table, NetSuiteFieldDefinition field)
            => new($"The {(field.Kind == NetSuiteFieldKind.Attachments ? "attachments" : "sublist")} column '{field.Column}' of record type '{table}' can only be read as a column of the main record. " +
                "It cannot be used in a condition, a sort, an aggregate or a joined record.");
    }
}
