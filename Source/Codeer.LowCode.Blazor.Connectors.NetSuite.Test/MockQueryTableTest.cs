using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// SuiteQL だけで読む表 (表の定義のファイル netsuite.&lt;データソース名&gt;.tables.json に利用者が書く表) を、モック + 本物のコネクター + 本体の ModuleDataIO で確かめる。
    /// モックの customrecord_sample をメタ情報のファイルから外し、表の定義のファイルに「行を一意に指す列は name」の表として書く。
    /// </summary>
    public class MockQueryTableTest
    {
        const string Tables = """
            {
              // 手で書くファイル (コメントと末尾のカンマは読み飛ばす)
              "Tables": [
                {
                  "Name": "customrecord_sample",
                  "Key": "name",
                  "Fields": [
                    { "Name": "name" },
                    { "Name": "custrecord_quantity", "Kind": "Integer" },
                    { "Name": "custrecord_amount", "Kind": "Number" },
                    { "Name": "custrecord_date", "Kind": "Date" },
                    { "Name": "custrecord_customer", "Kind": "Reference" },
                    { "Name": "custrecord_done", "Kind": "Boolean" },
                  ],
                },
              ],
            }
            """;

        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp()
        {
            _h = await MockHarness.StartAsync(null, null, AddModule);
            RemoveFromMetadata("customrecord_sample");
            WriteTables(Tables);
        }

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        static void AddModule(DesignData d)
        {
            var module = new ModuleDesign { Name = "SampleQ", DataSourceName = TestConnections.DataSourceName, DbTable = "customrecord_sample" };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "name" });
            module.Fields.Add(new NumberFieldDesign { Name = "Quantity", DbColumn = "custrecord_quantity" });
            module.Fields.Add(new NumberFieldDesign { Name = "Amount", DbColumn = "custrecord_amount" });
            module.Fields.Add(new DateFieldDesign { Name = "OrderDate", DbColumn = "custrecord_date" });
            module.Fields.Add(new BooleanFieldDesign { Name = "Done", DbColumn = "custrecord_done" });
            module.Fields.Add(new LinkFieldDesign
            {
                Name = "Customer",
                DbColumn = "custrecord_customer",
                SearchCondition = new SearchCondition("Customer"),
                ValueVariable = "Id.Value",
                DisplayTextVariable = "CompanyName.Value",
            });
            ((IEditableModuleDesign)d.Modules).Add(module);
        }

        void RemoveFromMetadata(string record)
        {
            var path = _h.Project.MetadataPath();
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            var records = root["Records"]!.AsArray();
            records.Remove(records.Single(e => e!["Name"]!.GetValue<string>() == record));
            File.WriteAllText(path, root.ToJsonString());
        }

        string TablesPath => Path.Combine(_h.Project.Directory, "ServerFiles", NetSuiteMetadataFile.GetQueryTablesFileName(TestConnections.DataSourceName));

        void WriteTables(string json) => File.WriteAllText(TablesPath, json, new UTF8Encoding(true));

        NetSuiteConnector Connector => (NetSuiteConnector)_h.Accessor.GetConnector(TestConnections.DataSourceName)!;

        static string Id(ModuleData data) => ((IdFieldData)data.Fields["Id"]).Value!;

        static T? Field<T>(ModuleData data, string name) where T : FieldDataBase
            => data.Fields.TryGetValue(name, out var value) ? (T)value : null;

        [Test]
        public async Task 表の一覧の最後に並び_行を指す列は必須で_ほかは書いた種類の型()
        {
            var tables = await Connector.GetTableDefinitionsAsync();

            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "customer", "employee", "item", "salesorder", "salesorder_item", "subsidiary", "customrecord_sample" }));
            var columns = tables.Last().Columns.ToDictionary(e => e.Name);
            Assert.That(columns.Keys, Is.EqualTo(new[] { "name", "custrecord_quantity", "custrecord_amount", "custrecord_date", "custrecord_customer", "custrecord_done" }));
            Assert.That((columns["name"].NetTypeFullName, columns["name"].IsNullable), Is.EqualTo((typeof(string).FullName, false)));
            Assert.That((columns["custrecord_quantity"].NetTypeFullName, columns["custrecord_quantity"].IsNullable), Is.EqualTo((typeof(long).FullName, true)));
            Assert.That(columns["custrecord_date"].NetTypeFullName, Is.EqualTo(typeof(DateOnly).FullName));
            Assert.That(columns["custrecord_customer"].RawDbTypeName, Is.EqualTo("REFERENCE"));
        }

        [Test]
        public async Task 一覧は行を指す列で並びを締め_リンク先の名前も読める()
        {
            //数量が空の行は並びの位置が決まらないので外す
            var condition = new SearchCondition("SampleQ")
            {
                LimitCount = 5,
                Condition = new FieldValueMatchCondition { SearchTargetVariable = "Quantity.Value", Comparison = MatchComparison.GreaterThanOrEqual, Value = new DecimalValue { Value = 1 } },
            };
            condition.SortConditions.Add(new SortCondition { Variable = "Quantity.Value", IsDescending = true });
            _h.Recorder.Clear();

            var result = await _h.IO.GetListAsync(condition, 0);

            var expected = MockHarness.Rows("customrecord_sample").Where(e => e.Number("custrecord_quantity") != null)
                .OrderByDescending(e => e.Number("custrecord_quantity")).Take(5).ToList();
            Assert.That(result.TotalCount, Is.EqualTo(14));
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected.Select(e => e.Text("name"))));
            Assert.That(Field<NumberFieldData>(result.Items[0], "Amount")!.Value, Is.EqualTo(expected[0].Number("custrecord_amount")));
            Assert.That(Field<DateFieldData>(result.Items[0], "OrderDate")!.Value, Is.EqualTo(expected[0].Date("custrecord_date")));
            Assert.That(Field<LinkFieldData>(result.Items[0], "Customer")!.Value, Is.EqualTo(expected[0].Ref("custrecord_customer")));
            Assert.That(Field<LinkFieldData>(result.Items[0], "Customer")!.DisplayText, Is.Not.Empty);
            //ページングの並びの最後は、表の定義のファイルに書いた行を指す列 (id ではない)
            var sql = JsonNode.Parse(_h.Recorder.Requests.First(e => e.Path.EndsWith("/suiteql") && e.Body.Contains("order by")).Body)!["q"]!.GetValue<string>();
            Assert.That(sql, Does.EndWith(".name"));
            Assert.That(sql, Does.Not.Contain("a0.id"));
            //REST のレコードは読まない
            Assert.That(_h.Recorder.Requests.Where(e => e.Path.Contains("/record/v1/")), Is.Empty);
        }

        [Test]
        public async Task 行を指す列の値で1件読める()
        {
            var row = MockHarness.Rows("customrecord_sample")[1];

            var result = await _h.IO.GetListAsync(new SearchCondition("SampleQ")
            {
                Condition = new FieldValueMatchCondition { SearchTargetVariable = "Id.Value", Comparison = MatchComparison.Equal, Value = new StringValue { Value = row.Text("name") } },
            }, 0);

            Assert.That(result.Items.Select(Id), Is.EqualTo(new[] { row.Text("name") }));
            Assert.That(Field<NumberFieldData>(result.Items[0], "Quantity")!.Value, Is.EqualTo(row.Number("custrecord_quantity")));
            Assert.That(Field<BooleanFieldData>(result.Items[0], "Done")!.Value, Is.EqualTo(row.Bool("custrecord_done")));
        }

        [TestCase("insert")]
        [TestCase("update")]
        [TestCase("delete")]
        public void 書き込みは送る前に断る(string kind)
        {
            var values = new List<ConnectorColumnValue> { new() { ColumnName = "custrecord_quantity", Value = 1L } };
            var key = new List<ConnectorColumnValue> { new() { ColumnName = "name", Value = "Order A-001" } };
            _h.Recorder.Clear();

            var ex = kind switch
            {
                "update" => Assert.ThrowsAsync<NetSuiteException>(() => Connector.UpdateAsync(new ConnectorUpdateCommand { TableName = "customrecord_sample", Values = values, Key = key })),
                "delete" => Assert.ThrowsAsync<NetSuiteException>(() => Connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "customrecord_sample", Key = key })),
                _ => Assert.ThrowsAsync<NetSuiteException>(() => Connector.InsertAsync(new ConnectorInsertCommand { TableName = "customrecord_sample", Values = values, KeyColumnNames = { "name" } })),
            };

            Assert.That(ex!.Message, Does.Contain("read-only"));
            Assert.That(ex.Kind, Is.EqualTo(NetSuiteErrorKind.NotSupported));
            Assert.That(_h.Recorder.Requests, Is.Empty);
        }

        [Test]
        public void 文が断られたら_行を指す列が読めることを確かめてから無い列を名指しする()
        {
            //custrecord_amount を読む文だけ 400 (SuiteQL に列が無いときと同じ)
            _h.Recorder.Intercept = async (request, next) =>
                request.RequestUri!.AbsolutePath.EndsWith("/suiteql") && (await request.Content!.ReadAsStringAsync()).Contains("custrecord_amount")
                    ? new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { Content = new StringContent("""{"o:errorDetails":[{"detail":"Invalid search query.","o:errorCode":"INVALID_PARAMETER"}]}""") }
                    : await next();
            _h.Recorder.Clear();

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => _h.IO.GetListAsync(new SearchCondition("SampleQ"), 0))!;

            Assert.That(ex.Message, Does.Contain("'custrecord_amount' of record type 'customrecord_sample'"));
            Assert.That(ex.Message, Does.Not.Contain("'custrecord_quantity'"));
            //確かめるのは定義に書いた行を指す列 (この表に id は無いかもしれない)
            var probes = _h.Recorder.Requests.Where(e => e.Path.EndsWith("/suiteql") && e.Body.Contains("nsc.")).Select(e => JsonNode.Parse(e.Body)!["q"]!.GetValue<string>()).ToList();
            Assert.That(probes, Does.Contain("select nsc.name from customrecord_sample nsc"));
            Assert.That(probes, Has.None.EqualTo("select nsc.id from customrecord_sample nsc"));
        }

        [Test]
        public async Task メタ情報のファイルに同じ名前のレコードがあればそちらを採る()
        {
            //subsidiary はメタ情報のファイルにある (id を持つ、書けるレコード)
            WriteTables("""{ "Tables": [ { "Name": "subsidiary", "Key": "name", "Fields": [ { "Name": "name" } ] } ] }""");

            var tables = await Connector.GetTableDefinitionsAsync();

            Assert.That(tables.Count(e => e.Name == "subsidiary"), Is.EqualTo(1));
            Assert.That(tables.Single(e => e.Name == "subsidiary").Columns.Select(e => e.Name), Does.Contain("id"));
        }

        [Test]
        public async Task ファイルを書き換えると次の読み出しから新しい定義になる()
        {
            Assert.That((await Connector.GetTableDefinitionAsync("customrecord_sample"))!.Columns, Has.Count.EqualTo(6));

            WriteTables("""{ "Tables": [ { "Name": "customrecord_sample", "Key": "name", "Fields": [ { "Name": "name" } ] } ] }""");

            Assert.That((await Connector.GetTableDefinitionAsync("customrecord_sample"))!.Columns.Select(e => e.Name), Is.EqualTo(new[] { "name" }));
        }

        [TestCase("""{ "Tables": [ { "Name": "t", "Key": "key", "Fields": [ { "Name": "name" } ] } ] }""", "key column 'key'")]
        [TestCase("""{ "Tables": [ { "Name": "t", "Fields": [ { "Name": "name" } ] } ] }""", "key column 'id'")]
        [TestCase("""{ "Tables": [ { "Name": "salesorder", "Fields": [ { "Name": "id" } ] } ] }""", "transaction record type")]
        [TestCase("""{ "Tables": [ { "Name": "t x", "Fields": [ { "Name": "id" } ] } ] }""", "table name")]
        [TestCase("""{ "Tables": [ { "Name": "t", "Fields": [ { "Name": "id" }, { "Name": "a b" } ] } ] }""", "column name")]
        [TestCase("""{ "Tables": [ { "Name": "t", "Fields": [ { "Name": "id" }, { "Name": "ID" } ] } ] }""", "more than once")]
        [TestCase("""{ "Tables": [ { "Name": "t", "Fields": [ { "Name": "id" }, { "Name": "lines", "Kind": "Sublist" } ] } ] }""", "Sublist")]
        [TestCase("""{ "Tables": [ """, "tables.json")]
        public void 書き誤りはファイルの名前と誤りの場所を入れたエラー(string json, string expected)
        {
            WriteTables(json);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => Connector.GetTableDefinitionsAsync())!;

            Assert.That(ex.Message, Does.Contain("netsuite.NS.tables.json").And.Contain(expected));
        }
    }
}
