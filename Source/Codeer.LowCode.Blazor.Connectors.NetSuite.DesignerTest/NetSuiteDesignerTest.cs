using Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest.Drivers;
using Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest.Harness;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest
{
    /// <summary>
    /// デザイナを起動して、NetSuite の設定を利用者と同じ流れで通す:
    /// プロジェクトを開く → Tools > NetSuite のメタ情報を更新 → レコードがテーブルとして出る → テーブルからモジュールを作る。
    /// 相手はモック (このプロセスの中で Kestrel に立てる)。
    /// </summary>
    [NonParallelizable]
    public class NetSuiteDesignerTest
    {
        const string DataSource = DesignProject.DataSourceName;
        static readonly string[] UpdateMenu = { "NetSuite のメタ情報を更新", "Update NetSuite Metadata" };
        static readonly string[] UpdatedMessage = { "NetSuite のメタ情報を更新しました。", "NetSuite metadata has been updated." };
        static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(120);
        static readonly TimeSpan Timeout = DesignerDriver.DefaultTimeout;

        MockServer _mock = null!;
        DesignProject _project = null!;
        readonly List<DesignerDriver> _designers = new();
        readonly List<IDisposable> _disposables = new();

        [SetUp]
        public async Task SetUp()
        {
            _mock = await MockServer.StartAsync();
            _project = new DesignProject(_mock.ServiceUrl);
        }

        [TearDown]
        public async Task TearDown()
        {
            //このテストが起動したデザイナだけを止める
            foreach (var designer in _designers) designer.Dispose();
            _designers.Clear();
            foreach (var disposable in _disposables) disposable.Dispose();
            _disposables.Clear();
            await _mock.DisposeAsync();
            _project.Dispose();
        }

        DesignerDriver Launch()
        {
            _project.CleanIdeState();
            var designer = DesignerDriver.Launch(_project.ProjectFile, LaunchLimit);
            _designers.Add(designer);
            return designer;
        }

        void Close(DesignerDriver designer)
        {
            designer.Dispose();
            _designers.Remove(designer);
        }

        static void UpdateMetadata(DesignerDriver designer)
        {
            var previous = designer.CurrentToast;
            designer.ClickExtensionMenu(UpdateMenu);
            var toast = designer.WaitForNewToast(previous, Timeout);
            Assert.That(toast.IsSuccess, Is.True, toast.Message);
            Assert.That(UpdatedMessage, Does.Contain(toast.Message));
        }

        static DesignerDriver.TableInfo Table(List<DesignerDriver.TableInfo> tables, string name)
            => tables.Single(e => e.Name == name);

        static DesignerDriver.ColumnInfo Column(DesignerDriver.TableInfo table, string name)
            => table.Columns.Single(e => e.Name == name);

        [Test]
        public void OpenProject_WithoutMetadataFile_HasNoTablesAndSendsNoRequest()
        {
            var designer = Launch();
            //開いた直後の非同期の処理が落ち着くのを待つ
            Thread.Sleep(2000);

            Assert.That(designer.GetTables(DataSource), Is.Empty);
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the designer must not call NetSuite when opening a project");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "no modal");
            Assert.That(designer.CurrentToast, Is.Null, "no error toast");
            Assert.That(File.Exists(_project.MetadataFile), Is.False);
            Assert.That(designer.GetExtensionMenuHeaders().Intersect(UpdateMenu), Is.Not.Empty);
        }

        [Test]
        public void UpdateMetadata_WritesFileAndShowsRecordsAsTables()
        {
            var designer = Launch();
            UpdateMetadata(designer);

            Assert.That(_mock.RequestCount, Is.GreaterThan(0));
            Assert.That(File.Exists(_project.MetadataFile), Is.True);
            using (var file = JsonDocument.Parse(File.ReadAllText(_project.MetadataFile)))
            {
                var records = file.RootElement.GetProperty("Records").EnumerateArray().Select(e => e.GetProperty("Name").GetString()).ToList();
                Assert.That(records, Is.EquivalentTo(MockServer.DefaultTables));
            }

            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(MockServer.DefaultTables));

            var customer = Table(tables, "customer");
            Assert.That(customer.Columns.Select(e => e.Name), Is.EquivalentTo(new[]
            {
                "id", "companyname", "email", "isinactive", "creditlimit", "priority", "startdate", "lastmodifieddate", "subsidiary", "emailpreference", "datecreated",
            }));
            Assert.That(Column(customer, "id").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Column(customer, "companyname").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Column(customer, "isinactive").NetTypeFullName, Is.EqualTo(typeof(bool).FullName));
            Assert.That(Column(customer, "creditlimit").NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            Assert.That(Column(customer, "priority").NetTypeFullName, Is.EqualTo(typeof(long).FullName));
            Assert.That(Column(customer, "startdate").NetTypeFullName, Is.EqualTo(typeof(DateOnly).FullName));
            Assert.That(Column(customer, "lastmodifieddate").NetTypeFullName, Is.EqualTo(typeof(DateTime).FullName));
            Assert.That(Column(customer, "subsidiary").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            //必須の項目は必須の列として見せる (デザイナが必須を提案する)
            Assert.That(Column(customer, "companyname").IsNullable, Is.False);
            Assert.That(Column(customer, "email").IsNullable, Is.True);

            var sample = Table(tables, "customrecord_sample");
            Assert.That(sample.Columns.Select(e => e.Name), Does.Contain("id").And.Contain("custrecord_customer").And.Contain("custrecord_recorded"));
            Assert.That(Table(tables, "subsidiary").Columns.Select(e => e.Name), Is.EquivalentTo(new[] { "id", "name", "country", "isinactive" }));

            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void CreateModuleFromTable_FieldsFollowColumns_AndDesignCheckPasses()
        {
            var designer = Launch();
            designer.SuspendFileWatcher();
            UpdateMetadata(designer);

            designer.CreateModuleFromTable("Customer", DataSource, "customer");
            designer.CreateModuleFromTable("Sample", DataSource, "customrecord_sample");
            Assert.That(designer.GetModuleNames(), Does.Contain("Customer").And.Contain("Sample"));
            Assert.That(File.Exists(Path.Combine(_project.Directory, "Modules", "Customer.mod.json")), Is.True);

            using (var customer = designer.GetModuleDesign("Customer"))
            {
                var root = customer.RootElement;
                Assert.That(root.GetProperty("DataSourceName").GetString(), Is.EqualTo(DataSource));
                Assert.That(root.GetProperty("DbTable").GetString(), Is.EqualTo("customer"));
                var fields = Fields(root);
                Assert.That(fields.Keys, Is.EquivalentTo(new[]
                {
                    "id", "companyname", "email", "isinactive", "creditlimit", "priority", "startdate", "lastmodifieddate", "subsidiary", "emailpreference", "datecreated",
                }));
                Assert.That(fields["id"].Type, Is.EqualTo("IdFieldDesign"));
                Assert.That(fields["companyname"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["isinactive"].Type, Is.EqualTo("BooleanFieldDesign"));
                Assert.That(fields["creditlimit"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["priority"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["startdate"].Type, Is.EqualTo("DateFieldDesign"));
                Assert.That(fields["lastmodifieddate"].Type, Is.EqualTo("DateTimeFieldDesign"));
                Assert.That(fields["lastmodifieddate"].SaveAsUtc, Is.True, "SaveAsUtc of a dateTime field");
                //参照は相手の internal ID の文字列
                Assert.That(fields["subsidiary"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["companyname"].IsRequired, Is.True);
            }
            using (var sample = designer.GetModuleDesign("Sample"))
            {
                var fields = Fields(sample.RootElement);
                Assert.That(fields["custrecord_recorded"].Type, Is.EqualTo("DateTimeFieldDesign"));
                Assert.That(fields["custrecord_recorded"].SaveAsUtc, Is.True);
                Assert.That(fields["custrecord_customer"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["custrecord_date"].Type, Is.EqualTo("DateFieldDesign"));
            }

            designer.OpenModule("Customer");
            designer.WaitFor(() => designer.IsModuleEditorOpen("Customer"), Timeout, "module editor opened");

            Assert.That(designer.RunDesignCheck(), Is.Empty);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public async Task Offline_ReopenProject_UsesSavedMetadataWithoutRequests()
        {
            var designer = Launch();
            designer.SuspendFileWatcher();
            UpdateMetadata(designer);
            designer.CreateModuleFromTable("Customer", DataSource, "customer");
            Close(designer);

            //NetSuite に届かない状態 (接続を受けてすぐ切る。来た接続を数える)
            await _mock.StopAsync();
            var dead = new DeadPort(_mock.Port);
            _disposables.Add(dead);

            designer = Launch();
            Thread.Sleep(2000);
            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(MockServer.DefaultTables));
            Assert.That(Table(tables, "customer").Columns.Select(e => e.Name), Does.Contain("lastmodifieddate"));

            designer.OpenModule("Customer");
            designer.WaitFor(() => designer.IsModuleEditorOpen("Customer"), Timeout, "module editor opened");
            Assert.That(designer.RunDesignCheck(), Is.Empty);

            Assert.That(dead.ConnectionCount, Is.EqualTo(0), "the designer must not call NetSuite");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
            Assert.That(designer.CurrentToast, Is.Null, "no error toast");
        }

        [Test]
        public async Task UpdateMetadata_WhenNetSuiteIsDown_ShowsErrorAndKeepsFile()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            var before = File.ReadAllText(_project.MetadataFile);

            await _mock.StopAsync();
            designer.ClickExtensionMenu(UpdateMenu);
            var message = designer.WaitForMessageWindowAndClose(TimeSpan.FromSeconds(60));
            TestContext.WriteLine("error message: " + message);
            Assert.That(message, Is.Not.Empty);

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllText(_project.MetadataFile), Is.EqualTo(before));
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(MockServer.DefaultTables));
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public async Task UpdateMetadata_AfterFieldAddedInNetSuite_ShowsNewColumn()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            Assert.That(Table(designer.GetTables(DataSource), "customer").Columns.Select(e => e.Name), Does.Not.Contain("custentity_sample_grade"));

            //NetSuite 側で項目を足した (同じ URL で、データを差し替えたモックを立て直す)
            await _mock.RestartAsync(MockServer.DataWithField("customer", "custentity_sample_grade", "integer", "Rank"));

            //更新するまではファイルの定義のまま
            Assert.That(Table(designer.GetTables(DataSource), "customer").Columns.Select(e => e.Name), Does.Not.Contain("custentity_sample_grade"));

            UpdateMetadata(designer);
            var rank = Column(Table(designer.GetTables(DataSource), "customer"), "custentity_sample_grade");
            Assert.That(rank.NetTypeFullName, Is.EqualTo(typeof(long).FullName));
            Assert.That(File.ReadAllText(_project.MetadataFile), Does.Contain("custentity_sample_grade"));
        }

        [Test]
        public void DesignCheck_WithoutMetadataFile_ShowsUpdateGuide_AndDoubleClickDoesNotFail()
        {
            _project.WriteModule("Customer", "customer");
            var designer = Launch();
            designer.SuspendFileWatcher();
            Thread.Sleep(2000);
            Assert.That(designer.GetTables(DataSource), Is.Empty);

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            //本体の「表が無い」1 件と、データソースごとのメタ情報の更新の案内 (このコネクター) 1 件
            Assert.That(check, Has.Count.EqualTo(2));
            Assert.That(check, Has.One.Contains(" Customer: ").And.Contains("'customer'").And.Contains($"'{DataSource}'"));
            Assert.That(check, Has.One.EqualTo("AppSettingsDesignCheckInfo : " + MissingMetadataMessage(DataSource))
                .Or.EqualTo("AppSettingsDesignCheckInfo : " + MissingMetadataMessageEnglish(DataSource)));
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);

            //メニューの Design Check と同じ入口で出力の一覧に出し、案内の行をダブルクリックする (位置を持たない指摘。全体設定のタブが開くだけで、エラーにならない)
            var rows = designer.RunDesignCheckToOutput(2);
            foreach (var e in rows) TestContext.WriteLine($"output: [{e.CheckerType}] [{e.Position}] {e.Detail}");
            var index = rows.FindIndex(e => e.Detail == MissingMetadataMessage(DataSource) || e.Detail == MissingMetadataMessageEnglish(DataSource));
            Assert.That(index, Is.GreaterThanOrEqualTo(0), "the guide is in the output");
            Assert.That(rows[index].CheckerType, Is.EqualTo("AppSettings"));
            Assert.That(rows[index].Position, Is.Empty);
            Assert.That(designer.IsAppSettingsEditorOpen(), Is.False);
            designer.DoubleClickOutputRow(index);
            designer.WaitFor(designer.IsAppSettingsEditorOpen, Timeout, "app settings editor opened");
            Thread.Sleep(1000);
            Assert.That(designer.HasExited, Is.False);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "no error modal by the double click");
            Assert.That(designer.CurrentToast, Is.Null, "no error toast");
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the design check must not call NetSuite");

            //案内のとおりに Tools のメニューで更新すると、指摘は無くなる
            UpdateMetadata(designer);
            Assert.That(designer.RunDesignCheck(), Is.Empty);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public async Task DesignCheck_RestColumnInListLayout_ShowsSlowListMessage_AndCanBeSuppressed()
        {
            //値を保存しない項目 (SuiteQL に列が無い = REST で読む列)
            await _mock.RestartAsync(MockServer.DataWithUnstoredField("customer", "custentity_calc", "number"));
            var fields = new Dictionary<string, string> { ["Calc"] = "custentity_calc", ["Credit"] = "creditlimit" };
            //一覧に置いている・一覧には置いていない (詳細だけ)・一覧に置いて指摘を抑止している
            _project.WriteModuleWithList("CustomerList", "customer", fields, new[] { "Id", "Credit", "Calc" });
            _project.WriteModuleWithList("CustomerDetailOnly", "customer", fields, new[] { "Id", "Credit" });
            _project.WriteModuleWithList("CustomerSuppressed", "customer", fields, new[] { "Id", "Calc" }, new[] { "NetSuiteDesignerInitializer:1" });
            //セルには無いが一覧が読む: データだけのフィールド・セルに出す詳細のレイアウト
            _project.WriteModuleWithList("CustomerDataOnly", "customer", fields, new[] { "Id" }, dataOnlyFields: new[] { "Calc" });
            _project.WriteModuleWithList("CustomerCellDetail", "customer", fields, new[] { "Id" }, cellDetailFields: new[] { "Calc" });
            var designer = Launch();
            designer.SuspendFileWatcher();
            UpdateMetadata(designer);

            var calc = Column(Table(designer.GetTables(DataSource), "customer"), "custentity_calc");
            Assert.That((calc.NetTypeFullName, calc.RawDbTypeName), Is.EqualTo((typeof(decimal).FullName, "REST NUMBER")));

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            Assert.That(check, Has.Count.EqualTo(3));
            Assert.That(check, Has.One.StartWith("LayoutDesignCheckInfo CustomerList.List: ").And.One.StartWith("LayoutDesignCheckInfo CustomerDataOnly.List: ").And.One.StartWith("LayoutDesignCheckInfo CustomerCellDetail.List: "));
            Assert.That(check, Has.All.Contain("(Calc)").And.All.Not.Contain("Credit"));
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void DesignCheck_WithMetadataFile_ShowsNoUpdateGuide()
        {
            _project.WriteModule("Customer", "customer");
            var designer = Launch();
            UpdateMetadata(designer);
            Close(designer);
            Assert.That(File.Exists(_project.MetadataFile), Is.True);

            //保存したメタ情報のファイルで開き直す
            designer = Launch();
            Thread.Sleep(2000);
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(MockServer.DefaultTables));
            Assert.That(designer.RunDesignCheck(), Is.Empty);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void DesignCheck_WithInvalidConnectionString_ShowsSettingsError_AndUpdateShowsError()
        {
            //必須の ClientId が無い接続文字列
            _project.WriteConnectionString(_project.ConnectionString.Replace("ClientId=mock-client;", ""));
            _project.WriteModule("Customer", "customer");
            var designer = Launch();
            designer.SuspendFileWatcher();
            Thread.Sleep(2000);
            Assert.That(designer.HasExited, Is.False, "the designer opens the project");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "no modal when opening");
            if (designer.CurrentToast != null)
            {
                var toast = designer.ReadCurrentToast();
                TestContext.WriteLine($"toast when opening: [{(toast.IsSuccess ? "success" : "error")}] {toast.Message}");
            }

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            //接続文字列の誤りが 1 件 (理由に項目名)。メタ情報の更新の案内は出さない (更新しても直らない)
            var errors = check.Where(e => e.StartsWith("AppSettingsDesignCheckInfo : " + SettingsErrorPrefix(DataSource), StringComparison.Ordinal)
                || e.StartsWith("AppSettingsDesignCheckInfo : " + SettingsErrorPrefixEnglish(DataSource), StringComparison.Ordinal)).ToList();
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Does.Contain("ClientId"));
            Assert.That(check, Has.None.Contains(MissingMetadataMessage(DataSource)).And.None.Contains(MissingMetadataMessageEnglish(DataSource)));

            //出力の一覧の行をダブルクリックしても、エラーにならない (全体設定のタブが開く)
            var rows = designer.RunDesignCheckToOutput(check.Count);
            foreach (var e in rows) TestContext.WriteLine($"output: [{e.CheckerType}] [{e.Position}] {e.Detail}");
            var index = rows.FindIndex(e => e.Detail.StartsWith(SettingsErrorPrefix(DataSource), StringComparison.Ordinal) || e.Detail.StartsWith(SettingsErrorPrefixEnglish(DataSource), StringComparison.Ordinal));
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            Assert.That(rows[index].CheckerType, Is.EqualTo("AppSettings"));
            designer.DoubleClickOutputRow(index);
            designer.WaitFor(designer.IsAppSettingsEditorOpen, Timeout, "app settings editor opened");
            Thread.Sleep(1000);
            Assert.That(designer.HasExited, Is.False);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "no error modal by the double click");

            //Tools のメニューで更新しても落ちない (エラーのメッセージが出る)
            designer.ClickExtensionMenu(UpdateMenu);
            var message = designer.WaitForMessageWindowAndClose(Timeout);
            TestContext.WriteLine("update error: " + message);
            Assert.That(message, Does.Contain("ClientId"));
            Assert.That(designer.HasExited, Is.False);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
            Assert.That(File.Exists(_project.MetadataFile), Is.False);
            Assert.That(_mock.RequestCount, Is.EqualTo(0));
        }

        static string SettingsErrorPrefix(string dataSource)
            => $"NetSuite のデータソース '{dataSource}' の接続文字列に誤りがあります: ";

        static string SettingsErrorPrefixEnglish(string dataSource)
            => $"The connection string of the NetSuite data source '{dataSource}' is invalid: ";

        static string MissingMetadataMessage(string dataSource)
            => $"NetSuite のデータソース '{dataSource}' のメタ情報がありません。メニューの Tools > NetSuite のメタ情報を更新 を実行してください。";

        static string MissingMetadataMessageEnglish(string dataSource)
            => $"There is no NetSuite metadata for the data source '{dataSource}'. Run Tools > Update NetSuite Metadata.";

        sealed record FieldInfo(string Type, bool SaveAsUtc, bool IsRequired);

        //DbColumn → フィールド
        static Dictionary<string, FieldInfo> Fields(JsonElement module)
        {
            var result = new Dictionary<string, FieldInfo>();
            foreach (var field in module.GetProperty("Fields").EnumerateArray())
            {
                if (!field.TryGetProperty("DbColumn", out var dbColumn) || dbColumn.ValueKind != JsonValueKind.String) continue;
                var type = field.GetProperty("TypeFullName").GetString()!.Split('.').Last();
                var saveAsUtc = field.TryGetProperty("SaveAsUtc", out var utc) && utc.ValueKind == JsonValueKind.True;
                var isRequired = field.TryGetProperty("IsRequired", out var required) && required.ValueKind == JsonValueKind.True;
                result[dbColumn.GetString()!] = new FieldInfo(type, saveAsUtc, isRequired);
            }
            return result;
        }
    }
}
