using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Db.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness
{
    /// <summary>
    /// 本体の ModuleDataIO を ConnectorDbAccessor + NetSuiteConnector (中身は FakeNetSuite) で動かす。
    /// モジュール: Subsidiary / Customer / CustomerLocked (lastmodifieddate で楽観ロック)。データソース名は "NS"。
    /// 表の定義は、作るときの偽物の定義 (Fake.Schemas) から一時フォルダに書いたメタ情報のファイル。
    /// </summary>
    public sealed class NetSuiteHarness : IDisposable
    {
        public FakeNetSuite Fake { get; } = new();
        public RecordingDbAccessor Inner { get; } = new();
        public List<TimeSpan> Delays { get; } = new();
        internal NetSuiteConnection Connection { get; }
        public ConnectorDbAccessor Accessor { get; }
        public DesignData Design { get; }
        public ModuleDataIO IO { get; }
        public TestProject Project { get; } = new();

        class Auth : IAuthenticationContext
        {
            public Task<string> GetCurrentUserIdAsync() => Task.FromResult("U1");
        }

        /// <param name="editDesign">モジュールを足す・変えるとき (ModuleDataIO を作る前に呼ぶ)。</param>
        /// <param name="editFake">偽物の定義を足す・変えるとき (メタ情報のファイルを書く前に呼ぶ)。</param>
        public NetSuiteHarness(Action<NetSuiteConnectionSettings>? edit = null, Action<DesignData>? editDesign = null, Action<FakeNetSuite>? editFake = null)
        {
            editFake?.Invoke(Fake);
            Project.WriteAsync(Fake.Schemas).GetAwaiter().GetResult();
            Connection = TestConnections.Create(Fake, Delays, edit);
            Accessor = new ConnectorDbAccessor(Inner, new NetSuiteConnector(Connection, Project.MetadataFile));
            Design = CreateDesign();
            editDesign?.Invoke(Design);
            IO = new ModuleDataIO(Design, new Auth(), Accessor, null!);
        }

        public void Dispose()
        {
            Fake.Dispose();
            Project.Dispose();
        }

        static DesignData CreateDesign()
        {
            var d = new DesignData();
            var modules = (IEditableModuleDesign)d.Modules;

            var subsidiary = new ModuleDesign { Name = "Subsidiary", DataSourceName = TestConnections.DataSourceName, DbTable = "subsidiary" };
            subsidiary.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            subsidiary.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "name" });
            modules.Add(subsidiary);

            var customer = new ModuleDesign { Name = "Customer", DataSourceName = TestConnections.DataSourceName, DbTable = "customer", CanCreate = true, CanUpdate = true, CanDelete = true };
            customer.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            customer.Fields.Add(new TextFieldDesign { Name = "CompanyName", DbColumn = "companyname" });
            customer.Fields.Add(new BooleanFieldDesign { Name = "IsInactive", DbColumn = "isinactive" });
            customer.Fields.Add(new NumberFieldDesign { Name = "CreditLimit", DbColumn = "creditlimit" });
            customer.Fields.Add(new DateFieldDesign { Name = "StartDate", DbColumn = "startdate" });
            customer.Fields.Add(new DateTimeFieldDesign { Name = "LastModified", DbColumn = "lastmodifieddate" });
            customer.Fields.Add(new LinkFieldDesign
            {
                Name = "Subsidiary",
                DbColumn = "subsidiary",
                SearchCondition = new SearchCondition("Subsidiary"),
                ValueVariable = "Id.Value",
                DisplayTextVariable = "Name.Value",
            });
            modules.Add(customer);

            var locked = new ModuleDesign { Name = "CustomerLocked", DataSourceName = TestConnections.DataSourceName, DbTable = "customer", CanCreate = true, CanUpdate = true, CanDelete = true };
            locked.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            locked.Fields.Add(new TextFieldDesign { Name = "CompanyName", DbColumn = "companyname" });
            locked.Fields.Add(new OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "lastmodifieddate" });
            modules.Add(locked);
            return d;
        }

        /// <summary>
        /// SuiteQL の応答を決める: select count(*) には count を、それ以外は rows を limit / offset で切り出して返す。
        /// </summary>
        public void RespondRows(List<Dictionary<string, string>> rows, int? count = null)
        {
            Fake.SuiteQl = call =>
            {
                if (call.Q.StartsWith("select count(*)"))
                {
                    return new SuiteQlResult { Items = new() { new() { ["cnt"] = (count ?? rows.Count).ToString() } } };
                }
                return new SuiteQlResult
                {
                    Items = rows.Skip(call.Offset).Take(call.Limit).ToList(),
                    HasMore = call.Offset + call.Limit < rows.Count,
                };
            };
        }

        /// <summary>customer の一覧の 1 行 (SuiteQL の結果の形。値は文字列。列は読む列の番号の別名 c0 = id, c1 = companyname)。</summary>
        public static Dictionary<string, string> CustomerRow(int id, string name)
            => new() { ["c0"] = id.ToString(), ["c1"] = name };
    }
}
