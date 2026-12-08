using NetSuite.Mock;
using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// メタ情報の更新のときに項目を SuiteQL で確かめること (SuiteQL に列が無い項目・長い文字の項目) と、その印の使い方。
    /// 見分けと読み書きはモック (値を保存しない項目・長い文字の項目を足したデータ)、障害との取り違えは HTTP の偽物で確かめる。
    /// </summary>
    public class SuiteQlFieldCheckTest
    {
        readonly List<MockHarness> _harnesses = new();

        [TearDown]
        public async Task TearDown()
        {
            foreach (var h in _harnesses) await h.DisposeAsync();
            _harnesses.Clear();
        }

        //既定のデータに、値を保存しない項目 (stored: false) と長い文字の項目 (longText) を顧客・受注・受注の明細に足す
        static MockNetSuite CreateMock()
        {
            var data = JsonNode.Parse(File.ReadAllText(MockHarness.DataPath))!;
            var records = data["records"]!.AsObject();

            var customer = records["customer"]!.AsObject();
            customer["fields"]!.AsObject()["custentity_note"] = JsonNode.Parse("""{ "type": "string", "longText": true }""");
            customer["fields"]!.AsObject()["custentity_calc"] = JsonNode.Parse("""{ "type": "number", "stored": false }""");
            var rows = customer["rows"]!.AsArray();
            //% と _ を含む値と、それを like の記号として読むと合ってしまう値
            rows[0]!.AsObject()["custentity_note"] = "100%_done";
            rows[1]!.AsObject()["custentity_note"] = "100xx done";
            rows[2]!.AsObject()["custentity_note"] = "abc";
            rows[3]!.AsObject()["custentity_note"] = "ABC";
            rows[0]!.AsObject()["custentity_calc"] = 12.5;

            var order = records["salesOrder"]!.AsObject();
            order["fields"]!.AsObject()["custbody_note"] = JsonNode.Parse("""{ "type": "string", "longText": true }""");
            order["fields"]!.AsObject()["custbody_calc"] = JsonNode.Parse("""{ "type": "string", "stored": false }""");
            var line = order["sublists"]!["item"]!["fields"]!.AsObject();
            line["custcol_note"] = JsonNode.Parse("""{ "type": "string", "longText": true }""");
            line["custcol_calc"] = JsonNode.Parse("""{ "type": "string", "stored": false }""");
            var orders = order["rows"]!.AsArray();
            orders[0]!.AsObject()["custbody_note"] = "head_1";
            orders[0]!.AsObject()["custbody_calc"] = "calc-1";
            orders[1]!.AsObject()["custbody_note"] = "headx1";
            orders[0]!["item"]!["items"]![0]!.AsObject()["custcol_note"] = "line%1";
            orders[0]!["item"]!["items"]![1]!.AsObject()["custcol_note"] = "linexx1";
            return MockNetSuite.FromJson(data.ToJsonString());
        }

        async Task<MockHarness> StartAsync()
        {
            var h = await MockHarness.StartAsync(CreateMock(), editDesign: design =>
            {
                var note = new ModuleDesign { Name = "CustomerNote", DataSourceName = TestConnections.DataSourceName, DbTable = "customer", CanUpdate = true };
                note.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
                note.Fields.Add(new TextFieldDesign { Name = "CompanyName", DbColumn = "companyname" });
                note.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "custentity_note" });
                note.Fields.Add(new NumberFieldDesign { Name = "Calc", DbColumn = "custentity_calc" });
                ((IEditableModuleDesign)design.Modules).Add(note);
            });
            _harnesses.Add(h);
            return h;
        }

        static NetSuiteMetadata Metadata(MockHarness h) => h.Project.MetadataFile.Load(TestConnections.DataSourceName);

        static FieldValueMatchCondition Match(string variable, MatchComparison comparison, MultiTypeValue value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value };

        static async Task<List<string>> IdsAsync(MockHarness h, MatchConditionBase condition)
            => (await h.IO.GetListAsync(new SearchCondition("CustomerNote") { Condition = condition }, 0)).Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value!).ToList();

        // ---------------------------------------------------------------- 見分け (メタ情報の更新)

        [Test]
        public async Task メタ情報の更新はSuiteQLに列が無い項目と長い文字の項目に印を付ける_レコードと取引と明細の表()
        {
            var h = await StartAsync();
            var metadata = Metadata(h);

            (bool InSuiteQl, bool LongText) Flags(string table, string column)
            {
                var field = metadata.Find(table)!.FindByColumn(column)!;
                return (field.IsInSuiteQl, field.IsLongText);
            }
            Assert.That(Flags("customer", "custentity_note"), Is.EqualTo((true, true)));
            Assert.That(Flags("customer", "custentity_calc"), Is.EqualTo((false, false)));
            Assert.That(Flags("salesorder", "custbody_note"), Is.EqualTo((true, true)));
            Assert.That(Flags("salesorder", "custbody_calc"), Is.EqualTo((false, false)));
            Assert.That(Flags("salesorder_item", "custcol_note"), Is.EqualTo((true, true)));
            Assert.That(Flags("salesorder_item", "custcol_calc"), Is.EqualTo((false, false)));

            //ほかの項目には印が付かない
            var flagged = metadata.Records.SelectMany(r => r.Fields.Where(f => !f.IsInSuiteQl || f.IsLongText).Select(f => r.Name + "." + f.Column)).ToList();
            Assert.That(flagged, Is.EquivalentTo(new[]
            {
                "customer.custentity_note", "customer.custentity_calc", "salesorder.custbody_note", "salesorder.custbody_calc", "salesorder_item.custcol_note", "salesorder_item.custcol_calc",
            }));
        }

        [Test]
        public async Task SuiteQLに列が無い項目は_レコードでは列にして明細の表では列にしない_ファイルには印つきで残る()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;

            var customer = (await connector.GetTableDefinitionAsync("customer"))!.Columns.Select(e => e.Name).ToList();
            Assert.That(customer, Does.Contain("custentity_note").And.Contain("custentity_calc"));
            var order = (await connector.GetTableDefinitionAsync("salesorder"))!.Columns.Select(e => e.Name).ToList();
            Assert.That(order, Does.Contain("custbody_calc"));
            //明細の表は SuiteQL の行だけで作るので、REST で読む列を持てない
            var lines = (await connector.GetTableDefinitionAsync("salesorder_item"))!.Columns.Select(e => e.Name).ToList();
            Assert.That(lines, Does.Contain("custcol_note").And.Not.Contain("custcol_calc"));

            var file = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Project.Directory, "ServerFiles", NetSuiteMetadataFile.GetFileName(TestConnections.DataSourceName))))!;
            JsonObject Field(string record, string name)
                => file["Records"]!.AsArray().Single(e => e!["Name"]!.GetValue<string>() == record)!["Fields"]!.AsArray().Single(e => e!["Name"]!.GetValue<string>() == name)!.AsObject();
            Assert.That(Field("customer", "custentity_calc")["NotInSuiteQl"]!.GetValue<bool>(), Is.True);
            Assert.That(Field("customer", "custentity_note")["LongText"]!.GetValue<bool>(), Is.True);
            //印の無い項目には書かない
            Assert.That(Field("customer", "companyName").ContainsKey("NotInSuiteQl") || Field("customer", "companyName").ContainsKey("LongText"), Is.False);
            Assert.That(Field("customer", "custentity_note").ContainsKey("NotInSuiteQl"), Is.False);
        }

        // ---------------------------------------------------------------- SuiteQL に列が無い項目 (REST で読む)

        static List<(string Id, decimal? Calc)> Calcs(IEnumerable<ModuleData> items)
            => items.Select(e => (((IdFieldData)e.Fields["Id"]).Value!, (e.Fields.GetValueOrDefault("Calc") as NumberFieldData)?.Value)).ToList();

        [Test]
        public async Task SuiteQLに列が無い項目は行ごとにRESTで読む_SuiteQLの文には入れない()
        {
            var h = await StartAsync();
            h.Recorder.Clear();

            var list = Calcs((await h.IO.GetListAsync(new SearchCondition("CustomerNote") { Condition = Match("Id.Value", MatchComparison.LessThanOrEqual, new StringValue { Value = "3" }) }, 0)).Items);

            Assert.That(list, Is.EquivalentTo(new (string, decimal?)[] { ("1", 12.5m), ("2", null), ("3", null) }));
            var sent = h.Recorder.Requests.Where(e => e.Path.EndsWith("/suiteql")).Select(e => JsonNode.Parse(e.Body!)!["q"]!.GetValue<string>()).ToList();
            Assert.That(sent, Is.Not.Empty.And.None.Contains("custentity_calc"));
            //行ごとにレコードを 1 回
            Assert.That(h.Recorder.Requests.Where(e => e.Method == HttpMethod.Get).Select(e => e.Path.Split('/')[^1]), Is.EquivalentTo(new[] { "1", "2", "3" }));
        }

        [Test]
        public async Task SuiteQLに列が無い項目を読まない読み出しはRESTを呼ばない()
        {
            var h = await StartAsync();
            h.Recorder.Clear();

            var condition = new SearchCondition("CustomerNote") { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = "1" }) };
            condition.SelectFields = new() { "Id", "CompanyName" };
            await h.IO.GetListAsync(condition, 0);

            Assert.That(h.Recorder.Requests.Where(e => e.Method == HttpMethod.Get), Is.Empty);
        }

        [Test]
        public async Task SuiteQLに列が無い項目も書ける_読み直すとその値()
        {
            var h = await StartAsync();
            var update = new ModuleData { Name = "CustomerNote" };
            update.Fields["Id"] = new IdFieldData { Value = "2" };
            update.Fields["Calc"] = new NumberFieldData { Value = 7.25m };

            var result = (await h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerNote", Id = "2", Update = new() { update } } })).Single();

            Assert.That(result.ExceptionMessage, Is.Null.Or.Empty);
            var read = Calcs((await h.IO.GetListAsync(new SearchCondition("CustomerNote") { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = "2" }) }, 0)).Items);
            Assert.That(read, Is.EqualTo(new (string, decimal?)[] { ("2", 7.25m) }));
        }

        [Test]
        public async Task SuiteQLに列が無い項目を条件と並びと集計と結合に使うと送る前に理由を言うエラー()
        {
            var h = await StartAsync();
            var before = h.Recorder.Requests.Count;
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            static ConnectorColumnRef C(string name, int? joinId = null) => new() { Name = name, JoinId = joinId };
            void AssertRestOnly(AsyncTestDelegate action, string column = "custentity_calc")
            {
                var ex = Assert.ThrowsAsync<NetSuiteException>(action);
                Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.NotSupported));
                Assert.That(ex.Message, Does.Contain($"'{column}'").And.Contain("read through REST"));
            }

            AssertRestOnly(() => IdsAsync(h, Match("Calc.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 1 })));
            var sorted = new SearchCondition("CustomerNote");
            sorted.SortConditions.Add(new SortCondition { Variable = "Calc.Value" });
            AssertRestOnly(() => h.IO.GetListAsync(sorted, 0));
            AssertRestOnly(() => h.IO.AggregateAsync(new AggregateCondition("CustomerNote") { Measures = { new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Calc.Value" } } }));
            //結合先の表の列として読む・結合の結び付きに使う
            AssertRestOnly(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = C("entity"), ToColumnName = "id" } } },
                Columns = { C("id"), C("custentity_calc", 0) },
            }));
            AssertRestOnly(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = C("id"), ToColumnName = "custentity_calc" } } },
                Columns = { C("id"), C("id", 0) },
            }));

            //結合の元の列 (LinkField の自分の列) にも使えない
            AssertRestOnly(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = C("custentity_calc"), ToColumnName = "id" } } },
                Columns = { C("id"), C("companyname", 0) },
            }));

            //明細の表の項目は REST で読めない (表の列でもない)
            var line = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery { Source = new ConnectorRowSource { TableName = "salesorder_item" }, Columns = { C("uniquekey"), C("custcol_calc") } }));
            Assert.That(line!.Message, Does.Contain("'custcol_calc'").And.Contain("cannot be read with SuiteQL"));

            Assert.That(h.Recorder.Requests.Count, Is.EqualTo(before));
        }

        [Test]
        public async Task RESTがレコードの読み出しを断る取引ではSuiteQLに列が無い項目は空_ほかの列は読める()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            var query = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Where = new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = "id" }, Comparison = ConnectorComparison.Equal, Value = "1" } },
                Columns = { new ConnectorColumnRef { Name = "id" }, new ConnectorColumnRef { Name = "custbody_calc" }, new ConnectorColumnRef { Name = "custbody_note" } },
            };
            Assert.That((await connector.SelectAsync(query)).Rows.Single(), Is.EqualTo(new object?[] { "1", "calc-1", "head_1" }));

            //ロックされた取引と同じく、レコードの GET だけ 400 にする
            h.Recorder.Intercept = (request, next) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/record/v1/salesorder/1")
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"o:errorDetails":[{"detail":"This record is locked.","o:errorCode":"USER_ERROR"}]}""") })
                : next();
            Assert.That((await connector.SelectAsync(query)).Rows.Single(), Is.EqualTo(new object?[] { "1", null, "head_1" }));
        }

        [Test]
        public async Task SuiteQLに列が無い項目と明細の列は_行ごとの1回のRESTで両方読む_idを読まない問い合わせでも読める()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            var query = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "salesorder", Where = new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = "id" }, Comparison = ConnectorComparison.Equal, Value = "1" } },
                Columns = { new ConnectorColumnRef { Name = "custbody_calc" }, new ConnectorColumnRef { Name = "item" } },
            };
            h.Recorder.Clear();
            var row = (await connector.SelectAsync(query)).Rows.Single();
            Assert.That(row[0], Is.EqualTo("calc-1"));
            Assert.That(row[1] as string, Does.Contain("Widget Small").And.Contain("Cable 1m"));
            Assert.That(h.Recorder.Requests.Count(e => e.Method == HttpMethod.Get), Is.EqualTo(1));

            //REST がレコードの読み出しを断る取引: 明細は SuiteQL から読めるが、SuiteQL に列が無い項目は空 (SuiteQL から作った明細の JSON を REST のレコードとして読まない)
            h.Recorder.Intercept = (request, next) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/record/v1/salesorder/1")
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"o:errorDetails":[{"detail":"This record is locked.","o:errorCode":"USER_ERROR"}]}""") })
                : next();
            row = (await connector.SelectAsync(query)).Rows.Single();
            Assert.That(row[0], Is.Null);
            Assert.That(row[1] as string, Does.Contain("Widget Small").And.Contain("Cable 1m"));
        }

        [TestCase("String", """{"f":"abc"}""", "abc")]
        [TestCase("String", """{"f":""}""", null)]
        [TestCase("String", """{"f":null}""", null)]
        [TestCase("String", """{}""", null)]
        [TestCase("String", """{"f":12}""", "12")]
        [TestCase("Reference", """{"f":{"id":"7","refName":"x"}}""", "7")]
        [TestCase("Reference", """{"f":{"id":7}}""", "7")]
        [TestCase("String", """{"f":{"id":"_a","refName":"A"}}""", "_a")]
        [TestCase("String", """{"f":{"items":[],"id":"1"}}""", null)]
        [TestCase("String", """{"f":{"addr1":"x"}}""", null)]
        [TestCase("String", """{"f":[1]}""", null)]
        [TestCase("Boolean", """{"f":true}""", true)]
        [TestCase("Boolean", """{"f":false}""", false)]
        [TestCase("Integer", """{"f":12}""", 12L)]
        [TestCase("Integer", """{"f":"x"}""", null)]
        public void RESTの値を列の型の値にする(string kindName, string json, object? expected)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Assert.That(NetSuiteConnector.ToRestColumnValue(document.RootElement, new NetSuiteFieldDefinition { RestName = "f", Column = "f", Kind = Enum.Parse<NetSuiteFieldKind>(kindName) }), Is.EqualTo(expected));
        }

        [Test]
        public void RESTの数と日付と日時を列の型の値にする()
        {
            static object? Convert(NetSuiteFieldKind kind, string json)
            {
                using var document = System.Text.Json.JsonDocument.Parse(json);
                return NetSuiteConnector.ToRestColumnValue(document.RootElement, new NetSuiteFieldDefinition { RestName = "f", Column = "f", Kind = kind });
            }
            Assert.That(Convert(NetSuiteFieldKind.Number, """{"f":12.5}"""), Is.EqualTo(12.5m));
            Assert.That(Convert(NetSuiteFieldKind.Date, """{"f":"2026-03-04"}"""), Is.EqualTo(new DateOnly(2026, 3, 4)));
            Assert.That(Convert(NetSuiteFieldKind.Date, """{"f":"x"}"""), Is.Null);
            //日時は UTC の値 (時差つきは UTC に直す)
            Assert.That(Convert(NetSuiteFieldKind.DateTime, """{"f":"2026-03-04T05:06:00Z"}"""), Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 0)));
            Assert.That(Convert(NetSuiteFieldKind.DateTime, """{"f":"2026-03-04T05:06:00+09:00"}"""), Is.EqualTo(new DateTime(2026, 3, 3, 20, 6, 0)));
        }

        [Test]
        public async Task 印の無い前の版のファイルの項目は全部SuiteQLにある普通の項目として読む()
        {
            var h = await StartAsync();
            var path = Path.Combine(h.Project.Directory, "ServerFiles", NetSuiteMetadataFile.GetFileName(TestConnections.DataSourceName));
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"NotInSuiteQl\": true", "\"ReadOnly\": false").Replace("\"LongText\": true", "\"ReadOnly\": false"));

            var fields = NetSuiteMetadataFile.FromProject(h.Project.Directory).Load(TestConnections.DataSourceName).Records.SelectMany(e => e.Fields).ToList();
            Assert.That(fields, Is.Not.Empty.And.All.Matches<NetSuiteFieldDefinition>(e => e.IsInSuiteQl && !e.IsLongText));
        }

        // ---------------------------------------------------------------- 長い文字の項目の条件・並び・集計

        [Test]
        public async Task 長い文字の項目の等しいと等しくないとInは全体の一致で比べる_記号は文字のまま()
        {
            var h = await StartAsync();

            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.Equal, new StringValue { Value = "100%_done" })), Is.EquivalentTo(new[] { "1" }));
            //大文字・小文字は区別する (ほかの文字の列の = と同じ)
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.Equal, new StringValue { Value = "abc" })), Is.EquivalentTo(new[] { "3" }));
            //等しくない: 値のある行のうち違うもの (空の行は合わない)
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.NotEqual, new StringValue { Value = "100%_done" })), Is.EquivalentTo(new[] { "2", "3", "4" }));
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.In, MultiTypeValue.Create(new List<string> { "abc", "100%_done", "none" }))), Is.EquivalentTo(new[] { "1", "3" }));
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.NotIn, MultiTypeValue.Create(new List<string> { "abc", "100%_done" }))), Is.EquivalentTo(new[] { "2", "4" }));

            //モックは実物と同じく長い文字の列の = / in を断るので、通ったのは like で書いたから
            var sent = h.Recorder.Requests.Where(e => e.Path.EndsWith("/suiteql")).Select(e => JsonNode.Parse(e.Body)!["q"]!.GetValue<string>()).ToList();
            Assert.That(sent, Has.Some.Contains("custentity_note like ? escape").And.None.Contains("custentity_note ="));
        }

        [Test]
        public async Task 長い文字の項目は部分一致と空の判定と並びと書き込みがほかの文字の項目と同じに使える()
        {
            var h = await StartAsync();

            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.Like, new StringValue { Value = "0%_d" })), Is.EquivalentTo(new[] { "1" }));
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.NotEqual, new NullValue())), Is.EquivalentTo(new[] { "1", "2", "3", "4" }));

            var sorted = new SearchCondition("CustomerNote") { Condition = Match("Note.Value", MatchComparison.NotEqual, new NullValue()) };
            sorted.SortConditions.Add(new SortCondition { Variable = "Note.Value", IsDescending = true });
            Assert.That((await h.IO.GetListAsync(sorted, 0)).Items.Select(e => ((TextFieldData)e.Fields["Note"]).Value), Is.EqualTo(new[] { "abc", "ABC", "100xx done", "100%_done" }));

            var update = new ModuleData { Name = "CustomerNote" };
            update.Fields["Id"] = new IdFieldData { Value = "5" };
            update.Fields["Note"] = new TextFieldData { Value = "written" };
            var result = (await h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerNote", Id = "5", Update = new() { update } } })).Single();
            Assert.That(result.ExceptionMessage, Is.Null.Or.Empty);
            Assert.That(await IdsAsync(h, Match("Note.Value", MatchComparison.Equal, new StringValue { Value = "written" })), Is.EquivalentTo(new[] { "5" }));
        }

        [Test]
        public async Task 長い文字の項目の大小の比較と集計は送る前に理由を言うエラー()
        {
            var h = await StartAsync();
            var before = h.Recorder.Requests.Count(e => e.Path.EndsWith("/suiteql"));

            var compare = Assert.ThrowsAsync<NetSuiteException>(() => IdsAsync(h, Match("Note.Value", MatchComparison.GreaterThan, new StringValue { Value = "a" })));
            Assert.That(compare!.Kind, Is.EqualTo(NetSuiteErrorKind.NotSupported));
            Assert.That(compare.Message, Does.Contain("'custentity_note'").And.Contain("long text field"));

            var group = Assert.ThrowsAsync<NetSuiteException>(() => h.IO.AggregateAsync(new AggregateCondition("CustomerNote")
            {
                Groups = { new ValueGroup { Variable = "Note.Value" } },
                Measures = { new AggregateMeasure { Function = AggregateFunction.Count } },
            }));
            Assert.That(group!.Message, Does.Contain("long text field").And.Contain("grouping"));

            var measure = Assert.ThrowsAsync<NetSuiteException>(() => h.IO.AggregateAsync(new AggregateCondition("CustomerNote")
            {
                Measures = { new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Note.Value" } },
            }));
            Assert.That(measure!.Message, Does.Contain("long text field").And.Contain("aggregate function"));

            //exists の結び付きの両側 (列どうしの比較になる)
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            foreach (var (inner, outer) in new[] { ("custentity_note", "companyname"), ("companyname", "custentity_note") })
            {
                var exists = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery
                {
                    Source = new ConnectorRowSource
                    {
                        TableName = "customer",
                        Where = new ConnectorExistsCondition
                        {
                            Source = new ConnectorRowSource
                            {
                                TableName = "customer",
                                Where = new ConnectorOuterColumnCondition { Column = new ConnectorColumnRef { Name = inner }, Comparison = ConnectorComparison.Equal, OuterColumn = new ConnectorColumnRef { Name = outer } },
                            },
                        },
                    },
                    Columns = { new ConnectorColumnRef { Name = "id" } },
                }));
                Assert.That(exists!.Message, Does.Contain("'custentity_note'").And.Contain("long text field").And.Contain("another column"));
            }

            //軸の表示名
            var display = Assert.ThrowsAsync<NetSuiteException>(() => connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "customer" },
                Groups = { new ConnectorAggregateGroup { Column = new ConnectorColumnRef { Name = "companyname" }, DisplayColumn = new ConnectorColumnRef { Name = "custentity_note" } } },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Count } },
            }));
            Assert.That(display!.Message, Does.Contain("'custentity_note'").And.Contain("long text field"));

            //結合の両側 (列どうしの比較になる)
            foreach (var (from, to) in new[] { ("custentity_note", "companyname"), ("companyname", "custentity_note") })
            {
                var join = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery
                {
                    Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = new ConnectorColumnRef { Name = from }, ToColumnName = to } } },
                    Columns = { new ConnectorColumnRef { Name = "id" }, new ConnectorColumnRef { Name = "id", JoinId = 0 } },
                }));
                Assert.That(join!.Message, Does.Contain("'custentity_note'").And.Contain("long text field").And.Contain("another column"));
            }

            //結合先が SuiteQL に無い列
            var missing = Assert.ThrowsAsync<NetSuiteException>(() => connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "customer", Joins = { new ConnectorJoin { JoinId = 0, TableName = "customer", FromColumn = new ConnectorColumnRef { Name = "id" }, ToColumnName = "custentity_calc" } } },
                Columns = { new ConnectorColumnRef { Name = "id" }, new ConnectorColumnRef { Name = "id", JoinId = 0 } },
            }));
            Assert.That(missing!.Message, Does.Contain("'custentity_calc'").And.Contain("read through REST"));

            Assert.That(h.Recorder.Requests.Count(e => e.Path.EndsWith("/suiteql")), Is.EqualTo(before));
        }

        [Test]
        public async Task 取引のヘッダと明細の表の長い文字の項目も_等しいとInと並びで読める()
        {
            var h = await StartAsync();
            var connector = h.Accessor.GetConnector(TestConnections.DataSourceName)!;
            static ConnectorColumnRef C(string name) => new() { Name = name };
            async Task<List<string>> KeysAsync(string table, string key, ConnectorCondition? where, string? orderBy = null)
            {
                var query = new ConnectorSelectQuery { Source = new ConnectorRowSource { TableName = table, Where = where }, Columns = { C(key) } };
                if (orderBy != null) query.OrderBy.Add(new ConnectorColumnOrder { Column = C(orderBy), IsDescending = true });
                return (await connector.SelectAsync(query)).Rows.Select(e => Convert.ToString(e[0])!).ToList();
            }

            //ヘッダ (transaction の派生表)。_ は文字のまま
            Assert.That(await KeysAsync("salesorder", "id", new ConnectorCompareCondition { Column = C("custbody_note"), Comparison = ConnectorComparison.Equal, Value = "head_1" }), Is.EqualTo(new[] { "1" }));
            Assert.That(await KeysAsync("salesorder", "id", new ConnectorInCondition { Column = C("custbody_note"), Values = { "head_1", "headx1" } }), Is.EquivalentTo(new[] { "1", "2" }));
            Assert.That(await KeysAsync("salesorder", "id", new ConnectorCompareCondition { Column = C("custbody_note"), Comparison = ConnectorComparison.NotEqual, Value = "head_1" }), Is.EqualTo(new[] { "2" }));
            Assert.That((await KeysAsync("salesorder", "id", new ConnectorIsNullCondition { Column = C("custbody_note"), IsNot = true }, "custbody_note")), Is.EqualTo(new[] { "2", "1" }));

            //明細の表 (transactionline)。% は文字のまま
            var all = await KeysAsync("salesorder_item", "uniquekey", new ConnectorIsNullCondition { Column = C("custcol_note"), IsNot = true }, "custcol_note");
            Assert.That(all, Has.Count.EqualTo(2));
            var one = await KeysAsync("salesorder_item", "uniquekey", new ConnectorCompareCondition { Column = C("custcol_note"), Comparison = ConnectorComparison.Equal, Value = "line%1" });
            Assert.That(one, Is.EqualTo(new[] { all[1] }));
            Assert.That(await KeysAsync("salesorder_item", "uniquekey", new ConnectorInCondition { Column = C("custcol_note"), Values = { "line%1" }, IsNot = true }), Is.EqualTo(new[] { all[0] }));

            var sent = h.Recorder.Requests.Where(e => e.Path.EndsWith("/suiteql")).Select(e => JsonNode.Parse(e.Body!)!["q"]!.GetValue<string>()).ToList();
            Assert.That(sent.Where(e => e.Contains("custbody_note") || e.Contains("custcol_note")), Has.None.Matches<string>(e => System.Text.RegularExpressions.Regex.IsMatch(e, @"cust(body|col)_note\s*(=|<>|in\b|not in\b)")));
        }

        // ---------------------------------------------------------------- モックの決まり (実物で確かめた SuiteQL の挙動)

        [TestCase("select c.id from customer c where c.custentity_note = 'abc'")]
        [TestCase("select c.id from customer c where 'abc' <> c.custentity_note")]
        [TestCase("select c.id from customer c where c.custentity_note < 'b'")]
        [TestCase("select c.id from customer c where c.custentity_note in ('abc')")]
        [TestCase("select c.id from customer c where c.custentity_note not in ('abc')")]
        [TestCase("select c.id from customer c where 1=0 and (c.custentity_note = c.custentity_note or c.id = c.id)")]
        [TestCase("select c.custentity_note as g, count(*) as n from customer c group by c.custentity_note")]
        [TestCase("select count(distinct c.custentity_note) as n from customer c")]
        [TestCase("select min(c.custentity_note) as n from customer c")]
        [TestCase("select case when c.custentity_note = 'abc' then 1 else 0 end as n from customer c")]
        [TestCase("select c.custentity_calc from customer c")]
        [TestCase("select t.custbody_calc from transaction t")]
        [TestCase("select l.custcol_calc from transactionline l")]
        public async Task モックは実物と同じく長い文字の列の比較と集計_値を保存しない項目の列を断る(string sql)
        {
            var h = await StartAsync();
            var ex = Assert.ThrowsAsync<NetSuiteException>(() => h.Connection.QuerySuiteQlAsync(sql, new(), 10, 0));
            Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [TestCase("select c.id, c.custentity_note from customer c where c.custentity_note like 'a%'", 1)]
        [TestCase("select c.id from customer c where c.custentity_note not like 'a%'", 3)]
        [TestCase("select c.id from customer c where c.custentity_note is not null order by c.custentity_note", 4)]
        [TestCase("select c.id from customer c where 1=0 and (c.companyname = c.companyname or c.email = c.email)", 0)]
        public async Task モックは実物と同じく長い文字の列のlikeと空の判定と並びを受け付ける(string sql, int rows)
        {
            var h = await StartAsync();
            Assert.That((await h.Connection.QuerySuiteQlAsync(sql, new(), 10, 0)).Items, Has.Count.EqualTo(rows));
        }
    }

    /// <summary>項目を SuiteQL で確かめる問い合わせの送り方と、障害との取り違えの防ぎ方 (HTTP の偽物)。</summary>
    public class SuiteQlFieldCheckRequestTest
    {
        FakeNetSuite _fake = null!;
        List<TimeSpan> _delays = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeNetSuite();
            _delays = new List<TimeSpan>();
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static NetSuiteRecordDefinition Record(string name, int columns)
        {
            var record = new NetSuiteRecordDefinition { Name = name };
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
            for (var i = 0; i < columns; i++) record.Fields.Add(new NetSuiteFieldDefinition { RestName = "c" + i, Column = "c" + i, Kind = i % 2 == 0 ? NetSuiteFieldKind.String : NetSuiteFieldKind.Number });
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "lines", Column = "lines", Kind = NetSuiteFieldKind.Sublist });
            return record;
        }

        static HttpResponseMessage Rejected(HttpStatusCode code = HttpStatusCode.BadRequest) => FakeNetSuite.ErrorDetails(code, ("Invalid search query.", "INVALID_PARAMETER", ""));

        //文が、その列を読んでいる・比べている (c1 が c10 に当たらないよう、後ろが名前の文字でないこと)
        static bool Uses(RecordedRequest request, string column)
            => request.IsSuiteQl && System.Text.RegularExpressions.Regex.IsMatch(request.Json!["q"]!.GetValue<string>(), $@"nsc\.{column}\b");

        static bool IsComparison(RecordedRequest request) => request.IsSuiteQl && request.Json!["q"]!.GetValue<string>().Contains("where 1=0");

        List<string> Queries => _fake.Requests.Where(e => e.IsSuiteQl).Select(e => e.Json!["q"]!.GetValue<string>()).ToList();

        [Test]
        public async Task 列をまとめて問い合わせ_断られたまとまりだけ半分に分けて絞り込む()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 100) };
            //c7 と c64 は SuiteQL に無い。c10 は長い文字 (列どうしの = を断る)
            _fake.Override(e => !IsComparison(e) && (Uses(e, "c7") || Uses(e, "c64")), _ => Rejected(), times: 1000);
            _fake.Override(e => IsComparison(e) && Uses(e, "c10"), _ => Rejected(), times: 1000);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default);

            var fields = records[0].Fields;
            Assert.That(fields.Where(e => !e.IsInSuiteQl).Select(e => e.Column), Is.EqualTo(new[] { "c7", "c64" }));
            Assert.That(fields.Where(e => e.IsLongText).Select(e => e.Column), Is.EqualTo(new[] { "c10" }));
            //全部の列を 1 つずつ確かめない (100 列で、まとまり 3 + 2 と絞り込みの分だけ)
            Assert.That(Queries, Has.Count.LessThan(60));
            //id と明細の列は確かめない。数の列は長い文字かを確かめない。無い列は長い文字かを確かめない
            Assert.That(Queries.Where(e => e.Contains("nsc.lines")), Is.Empty);
            Assert.That(Queries.Where(e => e.Contains("where 1=0") && (e.Contains("nsc.c1 ") || e.Contains("nsc.c64 "))), Is.Empty);
            Assert.That(_fake.Requests.Where(e => e.IsSuiteQl).All(e => e.Query("limit") == "1"), Is.True);
        }

        [Test]
        public async Task 取引のレコードは同じtransactionの表の列を1回だけ確かめ_主の行の列と明細の表はtransactionlineで確かめる()
        {
            NetSuiteRecordDefinition Transaction(string name)
            {
                var record = new NetSuiteRecordDefinition { Name = name };
                record.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
                record.Fields.Add(new NetSuiteFieldDefinition { RestName = "custbody_a", Column = "custbody_a", Kind = NetSuiteFieldKind.String });
                record.Fields.Add(new NetSuiteFieldDefinition { RestName = "department", Column = "department", Kind = NetSuiteFieldKind.Reference });
                return record;
            }
            var line = new NetSuiteRecordDefinition { Name = "salesorder_item", LineParent = "salesorder", LineSublist = "item" };
            line.Fields.Add(new NetSuiteFieldDefinition { RestName = "uniquekey", Column = "uniquekey", Kind = NetSuiteFieldKind.String });
            line.Fields.Add(new NetSuiteFieldDefinition { RestName = "custcol_a", Column = "custcol_a", Kind = NetSuiteFieldKind.String });
            var records = new List<NetSuiteRecordDefinition> { Transaction("salesorder"), Transaction("invoice"), line };
            _fake.Override(e => !IsComparison(e) && Uses(e, "custbody_a"), _ => Rejected(HttpStatusCode.InternalServerError), times: 1000);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default);

            //どちらの取引の定義にも印が付く
            Assert.That(records.Take(2).Select(e => e.FindByColumn("custbody_a")!.IsInSuiteQl), Is.All.False);
            Assert.That(records.SelectMany(e => e.Fields).Where(e => e.Column != "custbody_a"), Is.All.Matches<NetSuiteFieldDefinition>(e => e.IsInSuiteQl));
            //2 つの取引で 1 回分だけ (1 列なので、まとまり = 1 列の 1 回目と、確かめ直しの 2 件)
            Assert.That(Queries.Where(e => e.Contains("custbody_a")), Is.EqualTo(Enumerable.Repeat("select nsc.custbody_a from transaction nsc", 2)));
            Assert.That(Queries, Does.Contain("select nsc.department, nsc.custcol_a from transactionline nsc").Or.Contain("select nsc.custcol_a, nsc.department from transactionline nsc"));
        }

        [Test]
        public async Task 最後の1列は2回とも断られたときだけ決める_1回の500では決めない()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 2) };
            //c0 を読む問い合わせが 2 回だけ 500 (まとまり・1 列の 1 回目)。3 回目 (1 列の確かめ直し) は通る
            _fake.Override(e => !IsComparison(e) && Uses(e, "c0"), _ => FakeNetSuite.Status(HttpStatusCode.InternalServerError), times: 2);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default);

            Assert.That(records[0].Fields, Is.All.Matches<NetSuiteFieldDefinition>(e => e.IsInSuiteQl));
        }

        [Test]
        public void 列が無いと決める直前に表が読めなければ更新を失敗にする_障害を列が無いと取り違えない()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 4) };
            //最初の id の確かめは通り、その後は全部 500 (途中からの障害)
            var first = true;
            _fake.Override(e =>
            {
                if (!e.IsSuiteQl) return false;
                if (first && e.Json!["q"]!.GetValue<string>() == "select nsc.id from customer nsc") { first = false; return false; }
                return true;
            }, _ => FakeNetSuite.Status(HttpStatusCode.InternalServerError), times: 1000);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.ServiceUnavailable));
            Assert.That(ex.Message, Does.Contain("Update the NetSuite metadata again"));
        }

        [Test]
        [TestCase(HttpStatusCode.BadRequest)]
        [TestCase(HttpStatusCode.Forbidden)]
        [TestCase(HttpStatusCode.NotFound)]
        public async Task 取引の表の必ず在る列が読めなければ確かめず印を付けない(HttpStatusCode status)
        {
            //取引の表はここで初めて読む (ロールが取引を読めない環境では、ずっと断られる)
            var record = new NetSuiteRecordDefinition { Name = "salesorder" };
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "memo", Column = "memo", Kind = NetSuiteFieldKind.String });
            _fake.Override(e => e.IsSuiteQl, _ => Rejected(status), times: 1000);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(new() { record }, null, default);

            Assert.That(record.Fields, Is.All.Matches<NetSuiteFieldDefinition>(e => e.IsInSuiteQl && !e.IsLongText));
            //始めに 2 回・終わりに 1 回。ほかの問い合わせは送らない
            Assert.That(Queries, Is.EqualTo(Enumerable.Repeat("select nsc.id from transaction nsc", 3)));
        }

        [Test]
        public void 取引でないレコードの表が始めに読めなければ更新を失敗にする_定義を読むときに読めた表なので障害()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 4) };
            _fake.Override(e => e.IsSuiteQl, _ => Rejected(), times: 1000);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.ServiceUnavailable));
            Assert.That(Queries, Is.EqualTo(Enumerable.Repeat("select nsc.id from customer nsc", 2)));
        }

        [Test]
        public async Task 列を決める直前の確かめも1回の500では決めない()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 2) };
            _fake.Override(e => !IsComparison(e) && Uses(e, "c1"), _ => Rejected(), times: 1000);
            //id の確かめの 2 回目 (列を決める直前の 1 回目) だけ 500
            var count = 0;
            _fake.Override(e => e.IsSuiteQl && e.Json!["q"]!.GetValue<string>() == "select nsc.id from customer nsc" && ++count == 2, _ => FakeNetSuite.Status(HttpStatusCode.InternalServerError), times: 1);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default);

            Assert.That(records[0].Fields.Where(e => !e.IsInSuiteQl).Select(e => e.Column), Is.EqualTo(new[] { "c1" }));
        }

        [Test]
        public async Task 始めの必ず在る列の確かめは1回の500では決めない()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 4) };
            _fake.Override(e => e.IsSuiteQl && e.Json!["q"]!.GetValue<string>() == "select nsc.id from customer nsc", _ => FakeNetSuite.Status(HttpStatusCode.InternalServerError), times: 1);
            _fake.Override(e => !IsComparison(e) && Uses(e, "c1"), _ => Rejected(), times: 1000);

            await TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default);

            Assert.That(records[0].Fields.Where(e => !e.IsInSuiteQl).Select(e => e.Column), Is.EqualTo(new[] { "c1" }));
        }

        [Test]
        public void 始めに読めなかった取引の表が終わりに読めたら更新を失敗にする_確かめていない項目を確かめたことにしない()
        {
            var record = new NetSuiteRecordDefinition { Name = "salesorder" };
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "id", Column = "id", Kind = NetSuiteFieldKind.String });
            record.Fields.Add(new NetSuiteFieldDefinition { RestName = "memo", Column = "memo", Kind = NetSuiteFieldKind.String });
            var records = new List<NetSuiteRecordDefinition> { record };
            _fake.Override(e => e.IsSuiteQl, _ => FakeNetSuite.Status(HttpStatusCode.InternalServerError), times: 2);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.ServiceUnavailable));
            Assert.That(ex.Message, Does.Contain("Update the NetSuite metadata again"));
        }

        [Test]
        public void 列の問い合わせへの403は列が無いと扱わず更新の失敗になる()
        {
            var records = new List<NetSuiteRecordDefinition> { Record("customer", 4) };
            _fake.Override(e => e.IsSuiteQl && e.Json!["q"]!.GetValue<string>().Contains("nsc.c0"), _ => FakeNetSuite.Status(HttpStatusCode.Forbidden), times: 1000);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => TestConnections.Create(_fake, _delays).CheckSuiteQlColumnsAsync(records, null, default));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.PermissionDenied));
        }
    }
}
