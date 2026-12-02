using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// 本体の問い合わせの部品 → SuiteQL の文とパラメータ (<see cref="SuiteQlBuilder"/>)。NetSuite には送らない。
    /// 取引の表の読み替え (派生表・主の行・符号)・条件の種類ごとの書き方・拒否するものを、文の字面で確かめる。
    /// </summary>
    public class SuiteQlBuilderTest
    {
        static readonly Dictionary<string, NetSuiteRecordDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["customer"] = Definition("customer", FakeNetSuite.CustomerSchema),
            ["subsidiary"] = Definition("subsidiary", FakeNetSuite.SubsidiarySchema),
            ["salesorder"] = Header("salesorder"),
            ["purchaseorder"] = Header("purchaseorder"),
            ["vendorbill"] = Header("vendorbill"),
            ["creditmemo"] = Header("creditmemo"),
            ["salesorder_item"] = LineTable("salesorder"),
            ["invoice_item"] = LineTable("invoice"),
            ["estimate_item"] = LineTable("estimate"),
            ["opportunity_item"] = LineTable("opportunity"),
            ["creditmemo_item"] = LineTable("creditmemo"),
            ["itemreceipt_item"] = LineTable("itemreceipt"),
            ["oddrecord"] = Odd(),
        };

        //取引のヘッダの定義 (読み替えを確かめるのに要る項目と、明細・添付の列)
        static NetSuiteRecordDefinition Header(string name)
        {
            var table = new NetSuiteRecordDefinition { Name = name };
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "memo", Column = "memo", Kind = NetSuiteFieldKind.String });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "subsidiary", Column = "subsidiary", Kind = NetSuiteFieldKind.Reference });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "department", Column = "department", Kind = NetSuiteFieldKind.Reference });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "location", Column = "location", Kind = NetSuiteFieldKind.Reference });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "createdDate", Column = "createddate", Kind = NetSuiteFieldKind.DateTime });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "total", Column = "total", Kind = NetSuiteFieldKind.Number });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "taxTotal", Column = "taxtotal", Kind = NetSuiteFieldKind.Number });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "item", Column = "item", Kind = NetSuiteFieldKind.Sublist });
            table.AddAttachmentsField();
            return table;
        }

        //取引の明細の表 (<取引>_item)。列は明細の表の決まった列と、行の数量・単価・金額・日付
        static NetSuiteRecordDefinition LineTable(string parent)
        {
            var table = new NetSuiteRecordDefinition { Name = parent + "_item", LineParent = parent, LineSublist = "item" };
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "uniquekey", Column = "uniquekey", Kind = NetSuiteFieldKind.String });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "transaction", Column = "transaction", Kind = NetSuiteFieldKind.Reference });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "item", Column = "item", Kind = NetSuiteFieldKind.Reference });
            foreach (var column in new[] { "quantity", "rate", "amount", "grossamt", "tax1amt" })
                table.Fields.Add(new NetSuiteFieldDefinition { RestName = column, Column = column, Kind = NetSuiteFieldKind.Number });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "expectedShipDate", Column = "expectedshipdate", Kind = NetSuiteFieldKind.Date });
            return table;
        }

        //名前の検査に通らない列を持つ定義 (メタ情報のファイルが書き換えられた場合)
        static NetSuiteRecordDefinition Odd()
        {
            var table = new NetSuiteRecordDefinition { Name = "oddrecord" };
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
            table.Fields.Add(new NetSuiteFieldDefinition { RestName = "bad", Column = "bad name", Kind = NetSuiteFieldKind.String });
            return table;
        }

        static NetSuiteRecordDefinition Definition(string name, string schema)
        {
            using var json = JsonDocument.Parse(schema);
            return NetSuiteRecordDefinition.FromJsonSchema(name, json.RootElement);
        }

        static NetSuiteRecordDefinition Get(string name)
            => _definitions.TryGetValue(name, out var definition) ? definition : throw new NetSuiteException($"Record type '{name}' is not in the metadata.");

        static ConnectorColumnRef C(string column, int? joinId = null) => new() { Name = column, JoinId = joinId };

        static ConnectorSelectQuery Query(string table, ConnectorCondition? where, params string[] columns) => new()
        {
            Source = new ConnectorRowSource { TableName = table, Where = where },
            Columns = columns.Select(e => C(e)).ToList(),
        };

        static SuiteQlSelect Select(ConnectorSelectQuery query) => SuiteQlBuilder.Select(query, Get);

        //customer の id だけを読む文の where 句 (order by の前まで)
        static (string Where, List<string> Parameters) Where(ConnectorCondition condition)
        {
            var select = Select(Query("customer", condition, "id"));
            const string head = "select a0.id as c0 from customer a0 where ";
            Assert.That(select.Sql, Does.StartWith(head).And.EndWith(" order by a0.id"));
            return (select.Sql[head.Length..^" order by a0.id".Length], select.Parameters);
        }

        static ConnectorCompareCondition Compare(string column, ConnectorComparison comparison, object value) => new() { Column = C(column), Comparison = comparison, Value = value };

        // ---------------------------------------------------------------- 値・並び・ページング

        [Test]
        public void 文字の値は疑問符になり出現順にパラメータに入る()
        {
            var (where, parameters) = Where(new ConnectorAndCondition
            {
                Conditions =
                {
                    new ConnectorOrCondition { Conditions = { Compare("companyname", ConnectorComparison.Equal, "O'Neil"), Compare("companyname", ConnectorComparison.Equal, "B") } },
                    Compare("id", ConnectorComparison.Equal, "5"),
                },
            });
            Assert.That(where, Is.EqualTo("((a0.companyname = ?) or (a0.companyname = ?)) and (a0.id = ?)"));
            Assert.That(parameters, Is.EqualTo(new[] { "O'Neil", "B", "5" }));
        }

        [Test]
        public void 真偽と数と日付はリテラルになり日時は生の列とUTCの時点で比べる()
        {
            var (where, parameters) = Where(new ConnectorAndCondition
            {
                Conditions =
                {
                    Compare("isinactive", ConnectorComparison.Equal, false),
                    Compare("isinactive", ConnectorComparison.NotEqual, true),
                    Compare("creditlimit", ConnectorComparison.GreaterThanOrEqual, 10.5m),
                    Compare("creditlimit", ConnectorComparison.LessThan, 3),
                    Compare("startdate", ConnectorComparison.LessThan, new DateOnly(2026, 1, 2)),
                    Compare("lastmodifieddate", ConnectorComparison.GreaterThanOrEqual, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)),
                },
            });
            Assert.That(where, Is.EqualTo(
                "(a0.isinactive = 'F') and (a0.isinactive <> 'T') and (a0.creditlimit >= 10.5) and (a0.creditlimit < 3)" +
                " and (a0.startdate < TO_DATE('2026-01-02', 'YYYY-MM-DD'))" +
                " and (a0.lastmodifieddate >= FROM_TZ(TO_TIMESTAMP('2026-01-02 03:04:05', 'YYYY-MM-DD HH24:MI:SS'), 'UTC'))"));
            Assert.That(parameters, Is.Empty);
        }

        [Test]
        public void 日時の条件の値はLocalならUTCに直しそれ以外はUTCの値として書く()
        {
            //本体は DateTimeOffset からの変換で Local の DateTime を渡すことがある (書く値と同じ扱い)
            var local = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Local);
            var utcText = local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(Where(Compare("lastmodifieddate", ConnectorComparison.Equal, local)).Where,
                Is.EqualTo($"a0.lastmodifieddate = FROM_TZ(TO_TIMESTAMP('{utcText}', 'YYYY-MM-DD HH24:MI:SS'), 'UTC')"));
            Assert.That(Where(Compare("lastmodifieddate", ConnectorComparison.Equal, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Unspecified))).Where,
                Is.EqualTo("a0.lastmodifieddate = FROM_TZ(TO_TIMESTAMP('2026-01-02 12:00:00', 'YYYY-MM-DD HH24:MI:SS'), 'UTC')"));
        }

        [Test]
        public void 日付と日時の列は決まった書式の文字で読み日時はUTCに直してから包む()
        {
            var select = Select(Query("customer", null, "startdate", "lastmodifieddate", "creditlimit"));
            Assert.That(select.Sql, Is.EqualTo(
                "select TO_CHAR(a0.startdate, 'YYYY-MM-DD') as c0, TO_CHAR(SYS_EXTRACT_UTC(a0.lastmodifieddate), 'YYYY-MM-DD HH24:MI:SS') as c1," +
                " a0.creditlimit as c2 from customer a0 order by a0.id"));
            Assert.That(select.Columns.Select(e => (e.Index, e.SourceName)), Is.EqualTo(new[] { (0, "c0"), (1, "c1"), (2, "c2") }));
            Assert.That(select.Columns.Select(e => e.Kind), Is.EqualTo(new NetSuiteFieldKind?[] { NetSuiteFieldKind.Date, NetSuiteFieldKind.DateTime, NetSuiteFieldKind.Number }));
        }

        [Test]
        public void 並びの最後にidを足し既に主表のidで並べていれば足さない()
        {
            var query = Query("customer", null, "id");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("companyname"), IsDescending = true });
            query.Limit = 50;
            query.Offset = 100;
            var select = Select(query);
            Assert.That(select.Sql, Is.EqualTo("select a0.id as c0 from customer a0 order by a0.companyname desc, a0.id"));
            Assert.That((select.Limit, select.Offset), Is.EqualTo((50, 100)));

            var byId = Query("customer", null, "id");
            byId.OrderBy.Add(new ConnectorColumnOrder { Column = C("id"), IsDescending = true });
            Assert.That(Select(byId).Sql, Is.EqualTo("select a0.id as c0 from customer a0 order by a0.id desc"));
        }

        [Test]
        public void 日時の列の並びは生の列()
        {
            var query = Query("customer", null, "id");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("lastmodifieddate"), IsDescending = true });
            Assert.That(Select(query).Sql, Is.EqualTo("select a0.id as c0 from customer a0 order by a0.lastmodifieddate desc, a0.id"));
        }

        [Test]
        public void 件数の文には並びを付けない()
        {
            var count = SuiteQlBuilder.Count(new ConnectorRowSource { TableName = "customer", Where = Compare("isinactive", ConnectorComparison.Equal, false) }, Get);
            Assert.That(count.Sql, Is.EqualTo("select count(*) as cnt from customer a0 where a0.isinactive = 'F'"));
        }

        [Test]
        public void 部分一致は逆スラッシュで逃がしパーセントと下線は普通の文字()
        {
            var (where, parameters) = Where(new ConnectorContainsCondition { Column = C("companyname"), Text = @"a%b_c\d" });
            Assert.That(where, Is.EqualTo(@"a0.companyname like ? escape '\'"));
            Assert.That(parameters, Is.EqualTo(new[] { @"%a\%b\_c\\d%" }));
        }

        [Test]
        public void 含まないはnot_like()
        {
            var (where, parameters) = Where(new ConnectorContainsCondition { Column = C("companyname"), Text = "a_b", IsNot = true });
            Assert.That(where, Is.EqualTo(@"a0.companyname not like ? escape '\'"));
            Assert.That(parameters, Is.EqualTo(new[] { @"%a\_b%" }));
        }

        // ---------------------------------------------------------------- 条件の種類

        [Test]
        public void existsとnot_existsは結び付きの列を外側の別名で書き中の条件のパラメータも出現順()
        {
            ConnectorExistsCondition Exists(bool isNot) => new()
            {
                IsNot = isNot,
                Source = new ConnectorRowSource
                {
                    TableName = "subsidiary",
                    Where = new ConnectorAndCondition
                    {
                        Conditions =
                        {
                            new ConnectorOuterColumnCondition { Column = C("id"), Comparison = ConnectorComparison.Equal, OuterColumn = C("subsidiary") },
                            Compare("name", ConnectorComparison.Equal, "Japan"),
                        },
                    },
                },
            };
            var (where, parameters) = Where(new ConnectorAndCondition
            {
                Conditions = { Compare("companyname", ConnectorComparison.Equal, "A"), Exists(false), Exists(true), Compare("id", ConnectorComparison.Equal, "9") },
            });
            Assert.That(where, Is.EqualTo(
                "(a0.companyname = ?)" +
                " and (exists (select 1 from subsidiary a1 where (a1.id = a0.subsidiary) and (a1.name = ?)))" +
                " and (not exists (select 1 from subsidiary a2 where (a2.id = a0.subsidiary) and (a2.name = ?)))" +
                " and (a0.id = ?)"));
            Assert.That(parameters, Is.EqualTo(new[] { "A", "Japan", "Japan", "9" }));
        }

        [Test]
        public void 列どうしの比較は日時の列も生の列で比べる()
        {
            //日時の SYS_EXTRACT_UTC どうしの比較は、取引の派生表で SuiteQL が断る (実物で 400)
            var (where, _) = Where(new ConnectorExistsCondition
            {
                Source = new ConnectorRowSource { TableName = "customer", Where = new ConnectorOuterColumnCondition { Column = C("lastmodifieddate"), Comparison = ConnectorComparison.GreaterThan, OuterColumn = C("lastmodifieddate") } },
            });
            Assert.That(where, Is.EqualTo("exists (select 1 from customer a1 where a1.lastmodifieddate > a0.lastmodifieddate)"));
        }

        [Test]
        public void 外側の無いexistsの外の列は例外()
        {
            var e = Assert.Throws<NetSuiteException>(() => Where(new ConnectorOuterColumnCondition { Column = C("id"), Comparison = ConnectorComparison.Equal, OuterColumn = C("id") }))!;
            Assert.That(e.Message, Does.Contain("outer query"));
        }

        [Test]
        public void InとNotInは文字の値を出現順にパラメータに入れる()
        {
            var (inWhere, inParameters) = Where(new ConnectorInCondition { Column = C("companyname"), Values = { "a", "b" } });
            Assert.That(inWhere, Is.EqualTo("a0.companyname in (?, ?)"));
            Assert.That(inParameters, Is.EqualTo(new[] { "a", "b" }));

            var (notInWhere, _) = Where(new ConnectorInCondition { Column = C("creditlimit"), Values = { 1m, 2.5m }, IsNot = true });
            Assert.That(notInWhere, Is.EqualTo("a0.creditlimit not in (1, 2.5)"));
        }

        [Test]
        public void 日時の列のInは生の列とUTCの時点()
        {
            var (where, _) = Where(new ConnectorInCondition { Column = C("lastmodifieddate"), Values = { new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc) } });
            Assert.That(where, Is.EqualTo("a0.lastmodifieddate in (FROM_TZ(TO_TIMESTAMP('2026-03-04 05:06:07', 'YYYY-MM-DD HH24:MI:SS'), 'UTC'))"));
        }

        [Test]
        public void Orは子を括弧で包む()
        {
            var (where, _) = Where(new ConnectorOrCondition
            {
                Conditions = { Compare("isinactive", ConnectorComparison.Equal, true), new ConnectorIsNullCondition { Column = C("companyname") } },
            });
            Assert.That(where, Is.EqualTo("(a0.isinactive = 'T') or (a0.companyname is null)"));
        }

        [Test]
        public void どの行も合わないは1と0の比較()
        {
            Assert.That(Where(new ConnectorNoRowsCondition()).Where, Is.EqualTo("1=0"));
        }

        [Test]
        public void 空の判定はis_nullとis_not_nullで日時も生の列()
        {
            Assert.That(Where(new ConnectorIsNullCondition { Column = C("companyname") }).Where, Is.EqualTo("a0.companyname is null"));
            Assert.That(Where(new ConnectorIsNullCondition { Column = C("companyname"), IsNot = true }).Where, Is.EqualTo("a0.companyname is not null"));
            Assert.That(Where(new ConnectorIsNullCondition { Column = C("lastmodifieddate") }).Where, Is.EqualTo("a0.lastmodifieddate is null"));
        }

        // ---------------------------------------------------------------- 結合

        [Test]
        public void 結合は左外部結合で結合先の列も種類が分かる()
        {
            var query = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "subsidiary", FromColumn = C("subsidiary"), ToColumnName = "id" } } },
                Columns = { C("subsidiary"), C("name", 0) },
            };
            var select = Select(query);
            Assert.That(select.Sql, Is.EqualTo("select a0.subsidiary as c0, a1.name as c1 from customer a0 left join subsidiary a1 on a0.subsidiary=a1.id order by a0.id"));
            Assert.That(select.Columns.Select(e => e.Kind), Is.EqualTo(new NetSuiteFieldKind?[] { NetSuiteFieldKind.Reference, NetSuiteFieldKind.String }));
        }

        [Test]
        public void 数と文字の結合は両辺を文字にして比べる()
        {
            var query = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "subsidiary", FromColumn = C("creditlimit"), ToColumnName = "id", CompareAsText = true } } },
                Columns = { C("name", 0) },
            };
            Assert.That(Select(query).Sql, Is.EqualTo(
                "select a1.name as c0 from customer a0 left join subsidiary a1 on CAST(a0.creditlimit AS VARCHAR(255))=CAST(a1.id AS VARCHAR(255)) order by a0.id"));
        }

        // ---------------------------------------------------------------- 拒否

        [Test]
        public void 定義の無い表は例外_結合先とexistsの中も()
        {
            Assert.Throws<NetSuiteException>(() => Select(Query("employee", null, "id")));
            Assert.Throws<NetSuiteException>(() => Select(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "employee", FromColumn = C("id"), ToColumnName = "id" } } },
                Columns = { C("id") },
            }));
            Assert.Throws<NetSuiteException>(() => Where(new ConnectorExistsCondition { Source = new ConnectorRowSource { TableName = "employee" } }));
        }

        [Test]
        public void 無い列は例外_読む列と条件と並び()
        {
            Assert.That(Assert.Throws<NetSuiteException>(() => Select(Query("customer", null, "nosuchcolumn")))!.Message, Does.Contain("has no field 'nosuchcolumn'"));
            Assert.Throws<NetSuiteException>(() => Where(Compare("nosuchcolumn", ConnectorComparison.Equal, "a")));
            var query = Query("customer", null, "id");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("nosuchcolumn") });
            Assert.Throws<NetSuiteException>(() => Select(query));
        }

        [TestCase("item", "sublist")]
        [TestCase("files", "attachments")]
        public void 明細と添付の列は条件と並びと結合に使えない(string column, string kind)
        {
            Assert.That(Assert.Throws<NetSuiteException>(() => Select(Query("salesorder", Compare(column, ConnectorComparison.Equal, "1"), "id")))!.Message,
                Does.Contain($"The {kind} column '{column}'"));
            var ordered = Query("salesorder", null, "id");
            ordered.OrderBy.Add(new ConnectorColumnOrder { Column = C(column) });
            Assert.Throws<NetSuiteException>(() => Select(ordered));
            Assert.Throws<NetSuiteException>(() => Select(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = C(column), ToColumnName = "id" } } },
                Columns = { C("id") },
            }));
            //結合先の明細の列は読む列にもできない
            Assert.Throws<NetSuiteException>(() => Select(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "salesorder", FromColumn = C("id"), ToColumnName = "id" } } },
                Columns = { C(column, 0) },
            }));
        }

        [Test]
        public void 名前の検査に通らない表と列は例外()
        {
            Assert.That(Assert.Throws<NetSuiteException>(() => Select(Query("customer x", null, "id")))!.Message, Does.Contain("cannot be used as a name"));
            Assert.That(Assert.Throws<NetSuiteException>(() => Select(Query("oddrecord", null, "bad name")))!.Message, Does.Contain("cannot be used as a name"));
        }

        // ---------------------------------------------------------------- 取引のヘッダ (transaction の派生表)

        [Test]
        public void 取引の表は使う列だけを並べた派生表になる()
        {
            var select = Select(Query("salesorder", Compare("createddate", ConnectorComparison.GreaterThanOrEqual, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), "id", "memo", "subsidiary"));
            Assert.That(select.Sql, Is.EqualTo(
                "select a0.id as c0, a0.memo as c1, a0.subsidiary as c2" +
                " from (select nsh.createddate, nsh.id, nsh.memo, nsh.subsidiary from transaction nsh where nsh.type = 'SalesOrd') a0" +
                " where a0.createddate >= FROM_TZ(TO_TIMESTAMP('2026-01-02 03:04:05', 'YYYY-MM-DD HH24:MI:SS'), 'UTC') order by a0.id"));
        }

        [Test]
        public void 件数だけの取引の表はidだけを並べる()
        {
            var count = SuiteQlBuilder.Count(new ConnectorRowSource { TableName = "salesorder" }, Get);
            Assert.That(count.Sql, Is.EqualTo("select count(*) as cnt from (select nsh.id from transaction nsh where nsh.type = 'SalesOrd') a0"));
        }

        [TestCase("salesorder", "SalesOrd")]
        [TestCase("purchaseorder", "PurchOrd")]
        public void ヘッダの部門は取引の主の行から読み読む列と条件と並びと集計で使える(string table, string type)
        {
            var query = Query(table, Compare("department", ConnectorComparison.Equal, "7"), "id", "memo", "department");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("department") });
            var select = Select(query);
            Assert.That(select.Sql, Is.EqualTo(
                "select a0.id as c0, a0.memo as c1, a0.department as c2" +
                $" from (select nsm.department, nsh.id, nsh.memo from transaction nsh inner join transactionline nsm on nsm.transaction = nsh.id and nsm.mainline = 'T' where nsh.type = '{type}') a0" +
                " where a0.department = ? order by a0.department, a0.id"));
            Assert.That(select.Parameters, Is.EqualTo(new[] { "7" }));
            //SuiteQL に無い列を名指しするときは、主の行 (transactionline) の列として確かめる
            Assert.That(select.SourceColumns.Single(e => e.Column == "department").SqlTable, Is.EqualTo("transactionline"));
            Assert.That(select.SourceColumns.Single(e => e.Column == "memo").SqlTable, Is.EqualTo("transaction"));

            var aggregate = SuiteQlBuilder.Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = table },
                Groups = { new ConnectorAggregateGroup { Column = C("department") } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
            }, Get);
            Assert.That(aggregate.Select.Sql, Does.Contain(
                $"from (select nsh.id, nsm.department from transaction nsh inner join transactionline nsm on nsm.transaction = nsh.id and nsm.mainline = 'T' where nsh.type = '{type}') a0" +
                " group by a0.department"));
        }

        [Test]
        public void ヘッダの場所は確かめた取引だけ主の行から読む()
        {
            Assert.That(Select(Query("salesorder", null, "id", "location", "subsidiary")).Sql, Does.Contain(
                "from (select nsh.id, nsm.location, nsh.subsidiary from transaction nsh inner join transactionline nsm on nsm.transaction = nsh.id and nsm.mainline = 'T' where nsh.type = 'SalesOrd') a0"));
            Assert.That(Select(Query("purchaseorder", null, "id", "location")).Sql, Does.Contain(
                "from (select nsh.id, nsh.location from transaction nsh where nsh.type = 'PurchOrd') a0"));
        }

        [Test]
        public void 主の行から読むと確かめていない取引の部門はtransactionの列のまま()
        {
            Assert.That(Select(Query("vendorbill", null, "id", "department")).Sql, Does.Contain(
                "from (select nsh.id, nsh.department from transaction nsh where nsh.type = 'VendBill') a0"));
        }

        // ---------------------------------------------------------------- 符号 (SuiteQL の値が REST と逆の列)

        [TestCase("vendorbill", "VendBill")]
        [TestCase("creditmemo", "CustCred")]
        public void 符号が逆の取引のヘッダの合計と税は読む列と条件と集計で符号を戻す(string table, string type)
        {
            var select = Select(Query(table, Compare("total", ConnectorComparison.GreaterThanOrEqual, 100m), "id", "total", "taxtotal"));
            Assert.That(select.Sql, Is.EqualTo(
                $"select a0.id as c0, (- a0.total) as c1, (- a0.taxtotal) as c2 from (select nsh.total, nsh.id, nsh.taxtotal from transaction nsh where nsh.type = '{type}') a0" +
                " where (- a0.total) >= 100 order by a0.id"));

            var sum = SuiteQlBuilder.Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = table },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Sum, Column = C("total") } },
            }, Get);
            Assert.That(sum.Select.Sql, Does.StartWith("select sum((- a0.total)) as m0, "));
        }

        [TestCase("salesorder")]
        [TestCase("purchaseorder")]
        public void 符号が同じ取引と決まりの分からない取引のヘッダの合計はそのまま(string table)
        {
            Assert.That(Select(Query(table, null, "id", "total")).Sql, Does.StartWith("select a0.id as c0, a0.total as c1 from "));
        }

        //派生表に並べる列は文の中で使う順 (条件 → 読む列 → 並びに足す uniquekey)
        static string LineSource(string type, string columns)
            => $"(select {string.Join(", ", columns.Split(' ').Select(e => "tl." + e))} from transactionline tl inner join transaction t on t.id = tl.transaction" +
                $" where t.type = '{type}' and tl.mainline = 'F' and tl.taxline = 'F') a0";

        [TestCase("salesorder_item", "SalesOrd")]
        [TestCase("invoice_item", "CustInvc")]
        [TestCase("estimate_item", "Estimate")]
        [TestCase("opportunity_item", "Opprtnty")]
        public void 符号が逆の取引の明細の数量と金額は読む列と条件と並びで符号を戻し単価は戻さない(string table, string type)
        {
            var query = Query(table, new ConnectorAndCondition
            {
                Conditions = { Compare("quantity", ConnectorComparison.GreaterThanOrEqual, 5m), Compare("rate", ConnectorComparison.GreaterThan, 1m), Compare("amount", ConnectorComparison.LessThan, 100m) },
            }, "uniquekey", "quantity", "rate", "amount", "grossamt", "tax1amt", "expectedshipdate");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("amount"), IsDescending = true });
            var select = Select(query);
            Assert.That(select.Sql, Is.EqualTo(
                "select a0.uniquekey as c0, (- a0.quantity) as c1, a0.rate as c2, (- a0.amount) as c3, (- a0.grossamt) as c4, (- a0.tax1amt) as c5," +
                " TO_CHAR(a0.expectedshipdate, 'YYYY-MM-DD') as c6" +
                $" from {LineSource(type, "quantity rate amount uniquekey grossamt tax1amt expectedshipdate")}" +
                " where ((- a0.quantity) >= 5) and (a0.rate > 1) and ((- a0.amount) < 100) order by (- a0.amount) desc, a0.uniquekey"));
        }

        [Test]
        public void 符号が逆の取引の明細の集計は符号を戻した値で集める()
        {
            var aggregate = SuiteQlBuilder.Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "invoice_item" },
                Groups = { new ConnectorAggregateGroup { Column = C("item") } },
                Measures =
                {
                    new ConnectorAggregateMeasure { Function = AggregateFunction.Sum, Column = C("quantity") },
                    new ConnectorAggregateMeasure { Function = AggregateFunction.Max, Column = C("rate") },
                    new ConnectorAggregateMeasure { Function = AggregateFunction.Min, Column = C("tax1amt") },
                },
                Having = { new ConnectorAggregateHaving { MeasureIndex = 0, Comparison = ConnectorComparison.GreaterThan, Value = 10 } },
            }, Get);
            Assert.That(aggregate.Select.Sql, Does.Contain("sum((- a0.quantity)) as m0, max(a0.rate) as m1, min((- a0.tax1amt)) as m2"));
            Assert.That(aggregate.Select.Sql, Does.Contain("having sum((- a0.quantity)) > 10"));
            Assert.That(aggregate.Select.Sql, Does.Contain($"from {LineSource("CustInvc", "uniquekey item quantity rate tax1amt")}").Or.Contain("from (select tl.uniquekey, tl.item, tl.quantity, tl.rate, tl.tax1amt from transactionline tl"));
        }

        [TestCase("creditmemo_item", "CustCred")]
        [TestCase("itemreceipt_item", "ItemRcpt")]
        public void 符号が同じ取引の明細の表は符号を変えない(string table, string type)
        {
            var select = Select(Query(table, Compare("quantity", ConnectorComparison.GreaterThanOrEqual, 5m), "quantity", "amount", "grossamt", "tax1amt"));
            Assert.That(select.Sql, Is.EqualTo(
                $"select a0.quantity as c0, a0.amount as c1, a0.grossamt as c2, a0.tax1amt as c3 from {LineSource(type, "quantity amount grossamt tax1amt uniquekey")}" +
                " where a0.quantity >= 5 order by a0.uniquekey"));
        }

        [Test]
        public void 明細の表を結合しても符号を戻すのは明細の表の列だけ()
        {
            var select = Select(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "salesorder_item", FromColumn = C("id"), ToColumnName = "item" } } },
                Columns = { C("creditlimit"), C("amount", 0) },
            });
            Assert.That(select.Sql, Does.StartWith("select a0.creditlimit as c0, (- a1.amount) as c1 from customer a0 left join "));
        }

        // ---------------------------------------------------------------- 集計の並び

        [Test]
        public void 集計の並びは種類ごとにselectの項目の番号で並べ候補の順はcase式()
        {
            var aggregate = SuiteQlBuilder.Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "subsidiary", FromColumn = C("subsidiary"), ToColumnName = "id" } } },
                Groups = { new ConnectorAggregateGroup { Column = C("subsidiary") } },
                //利用者の値 (件数) の後ろに、本体が足した表示名の Min
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count }, new ConnectorAggregateMeasure { Function = AggregateFunction.Min, Column = C("name", 0) } },
                OrderBy =
                {
                    new ConnectorMeasureOrder { MeasureIndex = 0, IsDescending = true },
                    new ConnectorGroupEmptyLastOrder { GroupIndex = 0 },
                    new ConnectorGroupListOrder { GroupIndex = 0, Values = { "3", "1" }, IsDescending = true },
                    new ConnectorMeasureOrder { MeasureIndex = 1 },
                    new ConnectorGroupValueOrder { GroupIndex = 0 },
                },
            }, Get);
            const string rank = "case when a0.subsidiary = '3' then 0 when a0.subsidiary = '1' then 1 else 2 end";
            Assert.That(aggregate.Select.Sql, Is.EqualTo(
                "select a0.subsidiary as g0, case when a0.subsidiary is null then 1 else 0 end as z0, " + rank + " as r0, count(*) as m0, min(a1.name) as m1, count(*) as n" +
                " from customer a0 left join subsidiary a1 on a0.subsidiary=a1.id" +
                " group by a0.subsidiary, case when a0.subsidiary is null then 1 else 0 end, " + rank +
                " order by 4 desc, 2, 3 desc, 5, 1"));
        }

        [Test]
        public void 候補の順の値は数の列なら数で書く()
        {
            var aggregate = SuiteQlBuilder.Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder" },
                Groups = { new ConnectorAggregateGroup { Column = C("total") } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
                OrderBy = { new ConnectorGroupListOrder { GroupIndex = 0, Values = { 10m, 2.5m } } },
            }, Get);
            Assert.That(aggregate.Select.Sql, Does.Contain("case when a0.total = 10 then 0 when a0.total = 2.5 then 1 else 2 end as r0"));
            Assert.That(aggregate.Select.Parameters, Is.Empty);
        }
    }
}
