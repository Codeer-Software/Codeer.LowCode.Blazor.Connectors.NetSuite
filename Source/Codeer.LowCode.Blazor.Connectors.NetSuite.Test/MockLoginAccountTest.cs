using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// ユーザーモジュールを NetSuite の employee にしたとき、Extras のログイン (LoginAccountStore) がコネクター経由で行を読めるか。
    /// LoginAccountStore はモジュールの読み書きを通さず、コネクターのデータソースでは問い合わせの部品を直接コネクターに渡す。
    /// </summary>
    public class MockLoginAccountTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp()
            => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        //Example の Employee と同じ形 (ログイン ID = メール、外部ログイン名 = internal ID (NetSuiteLoginProvider のユーザー名)、表示名 = 名前。パスワード・有効フラグ・セッションの印なし)
        static (ModuleDesign Module, LoginAccountContractFieldDesign Contract) Employee()
        {
            var module = new ModuleDesign { Name = "Employee", DataSourceName = TestConnections.DataSourceName, DbTable = "employee" };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            module.Fields.Add(new TextFieldDesign { Name = "表示名", DbColumn = "entityid" });
            module.Fields.Add(new TextFieldDesign { Name = "メール", DbColumn = "email" });
            var contract = new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "メール", ExternalLoginName = "Id", DisplayName = "表示名" };
            module.Fields.Add(contract);
            return (module, contract);
        }

        LoginAccountStore CreateStore()
        {
            var (module, contract) = Employee();
            return new LoginAccountStore(module, contract, _h.Accessor);
        }

        [Test]
        public async Task 外部ログインの従業員のIDで従業員の行に解決できる()
        {
            var store = CreateStore();
            Assert.That((store.HasPassword, store.HasSessionStamp), Is.EqualTo((false, false)));

            var account = await store.FindByExternalLoginNameAsync("1");
            Assert.That(account, Is.Not.Null);
            Assert.That((account!.UserId, account.LoginName, account.DisplayName, account.SessionStamp), Is.EqualTo(("1", "ichiro.sato@example.com", "Ichiro Sato", (string?)null)));

            //送った SuiteQL: 値はパラメータ
            var query = _h.Recorder.Requests.Last(e => e.Path.EndsWith("/query/v1/suiteql"));
            Assert.That(query.Body, Does.Contain("from employee a0 where a0.id = ?"));
        }

        [Test]
        public async Task 無い従業員はnull()
        {
            var store = CreateStore();
            Assert.That(await store.FindByExternalLoginNameAsync("999"), Is.Null);
            Assert.That(await store.FindByLoginNameAsync("nobody@example.com"), Is.Null);
            Assert.That(await store.FindByExternalLoginNameAsync(""), Is.Null);
        }

        [Test]
        public async Task ログインIDでも探せる()
        {
            var account = await CreateStore().FindByLoginNameAsync("emily.brown@example.com");
            Assert.That((account?.UserId, account?.DisplayName), Is.EqualTo(("3", "Emily Brown")));
        }

        [Test]
        public async Task ユーザーがいるかを数えられる()
            => Assert.That(await CreateStore().AnyAsync(), Is.True);

        [Test]
        public async Task 論理削除の列が真の従業員はログインで見つからない()
        {
            //モックの従業員 4 は isInactive が真。論理削除のフィールドを結ぶと削除済みとして除く
            var (module, contract) = Employee();
            Assert.That(await new LoginAccountStore(module, contract, _h.Accessor).FindByLoginNameAsync("kenji.takahashi@example.com"), Is.Not.Null);

            module.Fields.Add(new BooleanFieldDesign { Name = SystemFieldNames.LogicalDelete, DbColumn = "isinactive" });
            var store = new LoginAccountStore(module, contract, _h.Accessor);
            Assert.That(await store.FindByLoginNameAsync("kenji.takahashi@example.com"), Is.Null);
            Assert.That(await store.FindByExternalLoginNameAsync("4"), Is.Null);
            Assert.That((await store.FindByExternalLoginNameAsync("1"))?.UserId, Is.EqualTo("1"));

            var query = _h.Recorder.Requests.Last(e => e.Path.EndsWith("/query/v1/suiteql"));
            Assert.That(query.Body, Does.Contain("a0.isinactive"));
        }

        [Test]
        public void 契約にセッションの印の列があるとコネクターでは対応していないと分かる例外()
        {
            var (module, contract) = Employee();
            module.Fields.Add(new TextFieldDesign { Name = "印", DbColumn = "custentity_stamp" });
            contract.DbColumnSessionStamp = "custentity_stamp";
            var e = Assert.Throws<InvalidOperationException>(() => new LoginAccountStore(module, contract, _h.Accessor));
            Assert.That(e!.Message, Does.Contain("DbColumnSessionStamp").And.Contain("not supported on a data source handled by a connector"));
        }

        [Test]
        public void ユーザーの追加はコネクターでは対応していないと分かる例外()
        {
            var (module, contract) = Employee();
            module.Fields.Add(new TextFieldDesign { Name = "ハッシュ", DbColumn = "custentity_hash" });
            module.Fields.Add(new TextFieldDesign { Name = "ソルト", DbColumn = "custentity_salt" });
            contract.DbColumnPasswordHash = "custentity_hash";
            contract.DbColumnPasswordSalt = "custentity_salt";
            var store = new LoginAccountStore(module, contract, _h.Accessor);
            var e = Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync("new.user@example.com", "password"));
            Assert.That(e!.Message, Does.Contain("adding a user is not supported on a data source handled by a connector"));
            Assert.That(_h.Recorder.Requests.Where(r => r.Path.Contains("/record/v1/employee")), Is.Empty, "書き込みが来ない");
        }

        [Test]
        public void デザインからも作れる()
        {
            var (module, _) = Employee();
            ((IEditableModuleDesign)_h.Design.Modules).Add(module);
            _h.Design.AppSettings.CurrentUserModuleDesignName = "Employee";
            Assert.That(LoginAccountStore.Create(_h.Design, _h.Accessor), Is.Not.Null);
        }
    }
}
