using NetSuite.Mock;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// 取引のヘッダの項目のうち、SuiteQL での場所が REST の項目と違うもの:
    /// transaction の表での名前が違う列 (営業担当 salesrep → employee など) と、主の行だけが持つ列 (作成元 createdfrom)。
    /// 対応表にある取引では SuiteQL で読めて条件・並び・集計に使え、対応表に無い取引では REST で読む列になる。
    /// </summary>
    public class SuiteQlHeaderColumnTest
    {
        MockHarness? _harness;

        [TearDown]
        public async Task TearDown()
        {
            if (_harness != null) await _harness.DisposeAsync();
            _harness = null;
        }

        //受注に営業担当・状態・作成元を足し、請求書 (営業担当・作成元・入金済みの額) を足す
        static MockNetSuite CreateMock()
        {
            var data = JsonNode.Parse(File.ReadAllText(MockHarness.DataPath))!;
            var records = data["records"]!.AsObject();

            var order = records["salesOrder"]!.AsObject();
            var fields = order["fields"]!.AsObject();
            fields["salesRep"] = JsonNode.Parse("""{ "type": "reference", "record": "employee" }""");
            fields["orderStatus"] = JsonNode.Parse("""{ "type": "string" }""");
            fields["createdFrom"] = JsonNode.Parse("""{ "type": "reference", "record": "salesOrder" }""");
            var orders = order["rows"]!.AsArray();
            orders[0]!.AsObject()["salesRep"] = JsonNode.Parse("""{ "id": "1" }""");
            orders[0]!.AsObject()["orderStatus"] = "B";
            orders[1]!.AsObject()["salesRep"] = JsonNode.Parse("""{ "id": "2" }""");
            orders[1]!.AsObject()["orderStatus"] = "A";
            orders[1]!.AsObject()["createdFrom"] = JsonNode.Parse("""{ "id": "1" }""");
            orders[2]!.AsObject()["salesRep"] = JsonNode.Parse("""{ "id": "1" }""");
            orders[2]!.AsObject()["orderStatus"] = "A";

            records["invoice"] = JsonNode.Parse("""
                {
                  "transactionType": "CustInvc",
                  "fields": {
                    "entity": { "type": "reference", "record": "customer", "required": true },
                    "salesRep": { "type": "reference", "record": "employee" },
                    "createdFrom": { "type": "reference", "record": "salesOrder" },
                    "amountPaid": { "type": "number" },
                    "amountRemaining": { "type": "number" }
                  },
                  "rows": [
                    { "id": 101, "entity": { "id": "1" }, "salesRep": { "id": "2" }, "createdFrom": { "id": "1" }, "amountPaid": 300, "amountRemaining": 975 },
                    { "id": 102, "entity": { "id": "2" }, "createdFrom": { "id": "2" }, "amountPaid": 0, "amountRemaining": 700 },
                    { "id": 103, "entity": { "id": "2" }, "salesRep": { "id": "1" }, "amountPaid": 50, "amountRemaining": 0 }
                  ]
                }
                """);
            return MockNetSuite.FromJson(data.ToJsonString());
        }

        async Task<MockHarness> StartAsync() => _harness = await MockHarness.StartAsync(CreateMock());

        static ConnectorColumnRef C(string name) => new() { Name = name };
        static ConnectorCompareCondition Compare(string column, ConnectorComparison comparison, object value) => new() { Column = C(column), Comparison = comparison, Value = value };
        static List<string> Sent(MockHarness h) => h.Recorder.Requests.Where(e => e.Path.EndsWith("/suiteql")).Select(e => JsonNode.Parse(e.Body)!["q"]!.GetValue<string>()).ToList();

        [Test]
        public async Task メタ情報の更新は対応表の表と列で項目を確かめる_対応表に無い取引の作成元はRESTで読む列()
        {
            var h = await StartAsync();
            var metadata = h.Project.MetadataFile.Load(TestConnections.DataSourceName);
            bool InSuiteQl(string table, string column) => metadata.Find(table)!.FindByColumn(column)!.IsInSuiteQl;

            Assert.Multiple(() =>
            {
                Assert.That(InSuiteQl("salesorder", "salesrep"), Is.True);
                Assert.That(InSuiteQl("salesorder", "orderstatus"), Is.True);
                Assert.That(InSuiteQl("invoice", "salesrep"), Is.True);
                Assert.That(InSuiteQl("invoice", "amountpaid"), Is.True);
                Assert.That(InSuiteQl("invoice", "amountremaining"), Is.True);
                Assert.That(InSuiteQl("invoice", "createdfrom"), Is.True);
                //受注の作成元は対応表に無い (transaction の表に列が無い)
                Assert.That(InSuiteQl("salesorder", "createdfrom"), Is.False);
            });

            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            var order = (await connector.GetTableDefinitionAsync("salesorder"))!.Columns.ToDictionary(e => e.Name, e => e.RawDbTypeName);
            Assert.That(order["salesrep"], Does.Not.StartWith(NetSuiteConnector.RestColumnTypePrefix));
            Assert.That(order["createdfrom"], Does.StartWith(NetSuiteConnector.RestColumnTypePrefix));
        }

        [Test]
        public async Task transactionでの名前が違う列は_その列で読んで条件と並びに使える()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;

            var result = await connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Where = Compare("salesrep", ConnectorComparison.Equal, "1") },
                Columns = { C("id"), C("salesrep"), C("orderstatus") },
                OrderBy = { new ConnectorColumnOrder { Column = C("orderstatus") }, new ConnectorColumnOrder { Column = C("id") } },
                IncludeTotalCount = true,
            });
            Assert.That(result.Rows, Is.EqualTo(new[] { new object?[] { "3", "1", "A" }, new object?[] { "1", "1", "B" } }));
            Assert.That(result.TotalCount, Is.EqualTo(2));

            var sent = Sent(h);
            Assert.That(sent, Has.Some.Contains("nsh.employee salesrep").And.Some.Contains("nsh.status orderstatus"));
            //REST では読まない
            Assert.That(h.Recorder.Requests.Where(e => e.Method == HttpMethod.Get && e.Path.Contains("/record/v1/salesorder/")), Is.Empty);

            var invoices = await connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "invoice", Where = Compare("amountpaid", ConnectorComparison.GreaterThan, 10m) },
                Columns = { C("id"), C("amountpaid"), C("amountremaining"), C("salesrep") },
                OrderBy = { new ConnectorColumnOrder { Column = C("amountremaining"), IsDescending = true } },
            });
            Assert.That(invoices.Rows, Is.EqualTo(new[] { new object?[] { "101", 300m, 975m, "2" }, new object?[] { "103", 50m, 0m, "1" } }));
        }

        [Test]
        public async Task transactionでの名前が違う列は_集計の軸と値に使える()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;

            var byStatus = await connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder" },
                Groups = { new ConnectorAggregateGroup { Column = C("orderstatus") } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
            });
            Assert.That(byStatus.Rows.Select(e => (e.GroupValues[0], Convert.ToInt32(e.MeasureValues[0]))), Is.EquivalentTo(new (object?, int)[] { ("A", 2), ("B", 1), (null, 1) }));

            var paid = await connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "invoice" },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Sum, Column = C("amountpaid") } },
            });
            Assert.That(Convert.ToDecimal(paid.Rows.Single().MeasureValues[0]), Is.EqualTo(350m));
        }

        [Test]
        public async Task 印の無い前の版のファイルで読めない列を探すときも_transactionでの名前で確かめる()
        {
            var h = await StartAsync();
            var path = Path.Combine(h.Project.Directory, "ServerFiles", NetSuiteMetadataFile.GetFileName(TestConnections.DataSourceName));
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"NotInSuiteQl\": true", "\"ReadOnly\": false"));
            var connector = new NetSuiteConnector(h.Connection, NetSuiteMetadataFile.FromProject(h.Project.Directory));
            h.Recorder.Clear();

            //受注の作成元は transaction の表に無い。印が無いので SuiteQL で読もうとして断られ、無い列を探す
            var ex = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder" },
                Columns = { C("id"), C("salesrep"), C("createdfrom") },
            }));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.NotSupported));
            Assert.That(ex.Message, Does.Contain("'createdfrom' of record type 'salesorder'").And.Not.Contain("'salesrep'").And.Contain("Update the NetSuite metadata"));
            Assert.That(Sent(h), Has.Some.EqualTo("select nsc.employee from transaction nsc").And.None.Contains("nsc.salesrep"));
        }

        [Test]
        public async Task 作成元は対応表の取引では主の行から読んで条件に使える_対応表に無い取引ではRESTで読む()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;

            var invoices = await connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "invoice", Where = Compare("createdfrom", ConnectorComparison.Equal, "1") },
                Columns = { C("id"), C("createdfrom") },
            });
            Assert.That(invoices.Rows, Is.EqualTo(new[] { new object?[] { "101", "1" } }));
            Assert.That(Sent(h), Has.Some.Contains("nsm.createdfrom"));

            //受注の作成元は REST で読む (列としては読める・条件には使えない)
            var orders = await connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Where = Compare("id", ConnectorComparison.Equal, "2") },
                Columns = { C("id"), C("createdfrom") },
            });
            Assert.That(orders.Rows, Is.EqualTo(new[] { new object?[] { "2", "1" } }));
            var ex = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Where = Compare("createdfrom", ConnectorComparison.Equal, "1") },
                Columns = { C("id") },
            }));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.NotSupported));
            Assert.That(ex.Message, Does.Contain("'createdfrom'").And.Contain("read through REST"));
        }
    }
}
