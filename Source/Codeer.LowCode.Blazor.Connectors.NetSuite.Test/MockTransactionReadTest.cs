using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using NetSuite.Mock;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// 取引の読み替え (主の行から読む部門・場所、SuiteQL で符号が逆の列、日時の列の比較) を、モック + 本物のコネクターで値まで確かめる。
    /// モックは実物と同じく、transaction 表に部門の列が無く場所が空 (主の行が持つ)、仕入請求の合計と税・請求書の明細の数量と金額の符号が REST と逆。
    /// </summary>
    public class MockTransactionReadTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp()
        {
            var data = JsonNode.Parse(File.ReadAllText(MockHarness.DataPath))!;
            var records = data["records"]!.AsObject();
            //受注に部門・場所・作成日時を足す
            var order = records["salesOrder"]!;
            order["fields"]!["department"] = JsonNode.Parse("""{ "type": "string", "title": "Department" }""");
            order["fields"]!["location"] = JsonNode.Parse("""{ "type": "string", "title": "Location" }""");
            order["fields"]!["createdDate"] = JsonNode.Parse("""{ "type": "dateTime", "title": "Date Created" }""");
            var rows = order["rows"]!.AsArray();
            string[] departments = ["D1", "D2", "D2", "D3"];
            for (var i = 0; i < rows.Count; i++)
            {
                rows[i]!["department"] = departments[i];
                rows[i]!["location"] = "L" + (i + 1);
                rows[i]!["createdDate"] = $"2026-04-0{i + 1}T10:00:00Z";
            }
            records["vendorBill"] = JsonNode.Parse("""
                { "transactionType": "VendBill",
                  "fields": { "memo": { "type": "string" }, "total": { "type": "number" }, "taxTotal": { "type": "number" } },
                  "rows": [ { "id": 11, "memo": "B1", "total": 500, "taxTotal": 50 }, { "id": 12, "memo": "B2", "total": 300, "taxTotal": 30 } ] }
                """);
            records["invoice"] = JsonNode.Parse("""
                { "transactionType": "CustInvc",
                  "fields": { "memo": { "type": "string" } },
                  "sublists": { "item": { "fields": { "quantity": { "type": "number" }, "rate": { "type": "number" }, "amount": { "type": "number" } } } },
                  "rows": [ { "id": 21, "memo": "I1", "item": { "items": [ { "quantity": 3, "rate": 10, "amount": 30 }, { "quantity": 1, "rate": 5, "amount": 5 } ] } } ] }
                """);
            _h = await MockHarness.StartAsync(MockNetSuite.FromJson(data.ToJsonString()));
        }

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        IDataSourceConnector Connector => _h.Accessor.GetConnector(TestConnections.DataSourceName)!;

        static ConnectorColumnRef C(string column, int? joinId = null) => new() { Name = column, JoinId = joinId };

        static ConnectorSelectQuery Query(string table, ConnectorCondition? where, params string[] columns) => new()
        {
            Source = new ConnectorRowSource { TableName = table, Where = where },
            Columns = columns.Select(e => C(e)).ToList(),
        };

        static ConnectorCompareCondition Compare(string column, ConnectorComparison comparison, object value) => new() { Column = C(column), Comparison = comparison, Value = value };

        //コネクターを通さずにモックの SuiteQL を読む (列の値は文字)
        List<JsonObject> Raw(string q)
        {
            var response = _h.Mock.QuerySuiteQl("1000", "0", "transient", new JsonObject { ["q"] = q }.ToJsonString());
            Assert.That(response.Status, Is.EqualTo(200), response.Body);
            return JsonNode.Parse(response.Body!)!["items"]!.AsArray().Select(e => e!.AsObject()).ToList();
        }

        [Test]
        public async Task ヘッダの部門と場所は主の行から読み条件と並びと集計も同じ値()
        {
            //transaction 表には部門の列が無く場所は空 (主の行が持つ)
            Assert.That(Raw("select location from transaction where type = 'SalesOrd'").Select(e => e["location"]), Has.All.Null);

            var all = (await Connector.SelectAsync(Query("salesorder", null, "id", "department", "location"))).Rows;
            Assert.That(all.Select(e => ((string)e[0]!, (string?)e[1], (string?)e[2])),
                Is.EqualTo(new[] { ("1", "D1", "L1"), ("2", "D2", "L2"), ("3", "D2", "L3"), ("4", "D3", "L4") }));

            var query = Query("salesorder", Compare("department", ConnectorComparison.Equal, "D2"), "id");
            query.OrderBy.Add(new ConnectorColumnOrder { Column = C("location"), IsDescending = true });
            Assert.That((await Connector.SelectAsync(query)).Rows.Select(e => (string)e[0]!), Is.EqualTo(new[] { "3", "2" }));

            var aggregate = await Connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder" },
                Groups = { new ConnectorAggregateGroup { Column = C("department") } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
                OrderBy = { new ConnectorGroupValueOrder { GroupIndex = 0 } },
            });
            Assert.That(aggregate.Rows.Select(e => (e.GroupValues[0], Convert.ToInt32(e.MeasureValues[0]))), Is.EqualTo(new (object?, int)[] { ("D1", 1), ("D2", 2), ("D3", 1) }));
        }

        [Test]
        public async Task 仕入請求の合計と税はSuiteQLでは符号が逆で読む列と条件と集計はRESTの値()
        {
            Assert.That(Raw("select total, taxtotal from transaction where type = 'VendBill' order by id").Select(e => (e["total"]!.ToString(), e["taxtotal"]!.ToString())),
                Is.EqualTo(new[] { ("-500", "-50"), ("-300", "-30") }));

            var rows = (await Connector.SelectAsync(Query("vendorbill", Compare("total", ConnectorComparison.GreaterThanOrEqual, 400m), "id", "total", "taxtotal"))).Rows;
            Assert.That(rows.Select(e => ((string)e[0]!, Convert.ToDecimal(e[1]), Convert.ToDecimal(e[2]))), Is.EqualTo(new[] { ("11", 500m, 50m) }));

            var sum = await Connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "vendorbill" },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Sum, Column = C("total") } },
            });
            Assert.That(Convert.ToDecimal(sum.Rows.Single().MeasureValues[0]), Is.EqualTo(800m));
        }

        [Test]
        public async Task 請求書の明細の数量と金額はSuiteQLでは符号が逆で明細の表はRESTの値()
        {
            Assert.That(Raw("select quantity, rate, amount from transactionline where transaction = 21 and mainline = 'F' order by id").Select(e => (e["quantity"]!.ToString(), e["rate"]!.ToString(), e["amount"]!.ToString())),
                Is.EqualTo(new[] { ("-3", "10", "-30"), ("-1", "5", "-5") }));

            var query = Query("invoice_item", Compare("amount", ConnectorComparison.GreaterThan, 10m), "quantity", "rate", "amount");
            var rows = (await Connector.SelectAsync(query)).Rows;
            Assert.That(rows.Select(e => (Convert.ToDecimal(e[0]), Convert.ToDecimal(e[1]), Convert.ToDecimal(e[2]))), Is.EqualTo(new[] { (3m, 10m, 30m) }));
        }

        [Test]
        public async Task 取引の日時の列をexistsの結び付きと結合に使っても読む列と一緒に読める()
        {
            //SYS_EXTRACT_UTC どうしの比較は、取引の派生表で実物が断る (モックも断る)。結び付き・結合は生の列で比べる
            var exists = Query("salesorder", new ConnectorExistsCondition
            {
                Source = new ConnectorRowSource
                {
                    TableName = "salesorder",
                    Where = new ConnectorAndCondition
                    {
                        Conditions =
                        {
                            new ConnectorOuterColumnCondition { Column = C("createddate"), Comparison = ConnectorComparison.LessThan, OuterColumn = C("createddate") },
                        },
                    },
                },
            }, "id", "createddate");
            var rows = (await Connector.SelectAsync(exists)).Rows;
            Assert.That(rows.Select(e => (string)e[0]!), Is.EqualTo(new[] { "2", "3", "4" }));
            Assert.That(rows.Select(e => e[1]), Has.All.InstanceOf<DateTime>());

            var join = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Joins = { new ConnectorJoin { JoinId = 0, TableName = "salesorder", FromColumn = C("createddate"), ToColumnName = "createddate" } } },
                Columns = { C("id"), C("createddate"), C("id", 0) },
            };
            Assert.That((await Connector.SelectAsync(join)).Rows.Select(e => ((string)e[0]!, (string)e[2]!)), Is.EqualTo(new[] { ("1", "1"), ("2", "2"), ("3", "3"), ("4", "4") }));
        }

        [TestCase(null, TestName = "日時そのままの軸で行を選ぶ集計")]
        [TestCase(DateBucket.Month, TestName = "日時の月の軸で行を選ぶ集計")]
        public async Task 取引の日時の軸で行を選ぶ集計(DateBucket? bucket)
        {
            //行を選ぶ集計の結合の条件に、日時の軸の式が外と中で 2 回出る (実物で通ることは確認済み)
            ConnectorAggregateQuery Query(int? limit) => new()
            {
                Source = new ConnectorRowSource { TableName = "salesorder" },
                Groups = { new ConnectorAggregateGroup { Column = C("createddate"), Bucket = bucket } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
                OrderBy = { new ConnectorGroupValueOrder { GroupIndex = 0, IsDescending = true } },
                Limit = limit,
            };
            var query = Query(null);
            ((ConnectorGroupValueOrder)query.OrderBy[0]).IsDescending = false;
            //作成日時の新しいほうから 2 つの軸の値の行だけ
            query.WithinGroupsOf = Query(2);
            var result = await Connector.AggregateAsync(query);
            //月の軸は 4 件とも 2026-04 (1 グループ)。そのままの軸は 4/3 と 4/4 の 2 グループ
            if (bucket == null)
                Assert.That(result.Rows.Select(e => ((DateTime)e.GroupValues[0]!, Convert.ToInt32(e.MeasureValues[0]))),
                    Is.EqualTo(new[] { (new DateTime(2026, 4, 3, 10, 0, 0), 1), (new DateTime(2026, 4, 4, 10, 0, 0), 1) }));
            else
                Assert.That(result.Rows.Select(e => ((DateTime)e.GroupValues[0]!, Convert.ToInt32(e.MeasureValues[0]))), Is.EqualTo(new[] { (new DateTime(2026, 4, 1), 4) }));
        }

        [TestCase("SYS_EXTRACT_UTC(s.createddate) = SYS_EXTRACT_UTC(s.createddate)", false, TestName = "モックは取引の日時のSYS_EXTRACT_UTCどうしの比較を断る")]
        [TestCase("SYS_EXTRACT_UTC(s.createddate) >= TO_DATE('2026-01-01', 'YYYY-MM-DD')", false, TestName = "モックは取引の日時のSYS_EXTRACT_UTCと値の比較を読む列と一緒なら断る")]
        [TestCase("s.createddate >= FROM_TZ(TO_TIMESTAMP('2026-01-01 00:00:00', 'YYYY-MM-DD HH24:MI:SS'), 'UTC')", true, TestName = "モックは取引の日時の生の列と値の比較を受け付ける")]
        [TestCase("SYS_EXTRACT_UTC(s.createddate) like '%2026%'", true, TestName = "モックは取引の日時のSYS_EXTRACT_UTCの部分一致を受け付ける")]
        public void モックの取引の日時の比較(string where, bool accepted)
        {
            var q = "select s.id, TO_CHAR(SYS_EXTRACT_UTC(s.createddate), 'YYYY-MM-DD HH24:MI:SS') as d" +
                $" from (select nsh.id, nsh.createddate from transaction nsh where nsh.type = 'SalesOrd') s where {where}";
            var response = _h.Mock.QuerySuiteQl("10", "0", "transient", new JsonObject { ["q"] = q }.ToJsonString());
            Assert.That(response.Status, Is.EqualTo(accepted ? 200 : 400), response.Body);
        }

        [Test]
        public void モックは派生表でない表のSYS_EXTRACT_UTCと値の比較は受け付ける()
        {
            var response = _h.Mock.QuerySuiteQl("10", "0", "transient", new JsonObject
            {
                ["q"] = "select c.id, TO_CHAR(SYS_EXTRACT_UTC(c.lastmodifieddate), 'YYYY-MM-DD HH24:MI:SS') as d from customer c where SYS_EXTRACT_UTC(c.lastmodifieddate) >= TO_DATE('2000-01-01', 'YYYY-MM-DD')",
            }.ToJsonString());
            Assert.That(response.Status, Is.EqualTo(200), response.Body);
        }
    }
}
