using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    public class NetSuiteConnectionSettingsTest
    {
        static DataSource Source(string connectionString)
            => new() { Name = "NS", DataSourceType = DataSourceType.Connector, ConnectionString = connectionString };

        [TestCase("")]
        [TestCase("Data Source=localhost;User Id=a;Password=b")]
        [TestCase("Provider=OraOLEDB;ServiceUrl=https://x")]
        [TestCase("this is not a connection string")]
        public void NetSuiteでなければnull(string connectionString)
        {
            Assert.That(NetSuiteConnectionSettings.FromDataSource(Source(connectionString)), Is.Null);
        }

        [Test]
        public void 各キーを読む()
        {
            var settings = NetSuiteConnectionSettings.FromDataSource(Source(
                "provider=netsuite;ServiceUrl=https://1234567.suitetalk.api.netsuite.com/;ClientId=cid;CertificateId=kid;PrivateKeyPath=C:\\keys\\ns.pem;" +
                "PrivateKey=\"-----BEGIN PRIVATE KEY-----\\nAB+/=\\n-----END PRIVATE KEY-----\";Algorithm=ES256;Scope=rest_webservices,restlets;" +
                "TimeoutSeconds=30;MaxConcurrency=2;MaxRows=500"))!;
            Assert.That(settings, Is.Not.Null);
            Assert.That(settings.Name, Is.EqualTo("NS"));
            Assert.That(settings.ServiceUrl, Is.EqualTo("https://1234567.suitetalk.api.netsuite.com"));
            Assert.That(settings.ClientId, Is.EqualTo("cid"));
            Assert.That(settings.CertificateId, Is.EqualTo("kid"));
            Assert.That(settings.PrivateKeyPath, Is.EqualTo("C:\\keys\\ns.pem"));
            Assert.That(settings.PrivateKey, Is.EqualTo("-----BEGIN PRIVATE KEY-----\\nAB+/=\\n-----END PRIVATE KEY-----"));
            Assert.That(settings.Algorithm, Is.EqualTo("ES256"));
            Assert.That(settings.Scope, Is.EqualTo("rest_webservices,restlets"));
            Assert.That(settings.TimeoutSeconds, Is.EqualTo(30));
            Assert.That(settings.MaxConcurrency, Is.EqualTo(2));
            Assert.That(settings.MaxRows, Is.EqualTo(500));
        }

        [Test]
        public void 書かなければ既定値()
        {
            var settings = NetSuiteConnectionSettings.FromDataSource(Source("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;TimeoutSeconds=abc;MaxConcurrency=0;MaxRows=-1"))!;
            Assert.That(settings.Algorithm, Is.EqualTo("PS256"));
            Assert.That(settings.Scope, Is.EqualTo("rest_webservices"));
            Assert.That(settings.TimeoutSeconds, Is.EqualTo(100));
            Assert.That(settings.MaxConcurrency, Is.EqualTo(4));
            Assert.That(settings.MaxRows, Is.EqualTo(10000));
            Assert.That(settings.ClientId, Is.Empty);
            Assert.That(settings.PrivateKey, Is.Empty);
        }

        [Test]
        public void Validate_揃っていれば通る()
        {
            Assert.DoesNotThrow(() => TestConnections.CreateSettings().Validate());
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => { e.PrivateKey = ""; e.PrivateKeyPath = "C:\\keys\\ns.pem"; }).Validate());
        }

        [TestCase(nameof(NetSuiteConnectionSettings.ServiceUrl))]
        [TestCase(nameof(NetSuiteConnectionSettings.ClientId))]
        [TestCase(nameof(NetSuiteConnectionSettings.CertificateId))]
        public void Validate_必須の欠落(string name)
        {
            var settings = TestConnections.CreateSettings(e => typeof(NetSuiteConnectionSettings).GetProperty(name)!.SetValue(e, " "));
            var ex = Assert.Throws<NetSuiteException>(() => settings.Validate());
            Assert.That(ex!.Message, Does.Contain(name));
        }

        [Test]
        public void Validate_秘密鍵がどちらも無い()
        {
            var settings = TestConnections.CreateSettings(e => { e.PrivateKey = ""; e.PrivateKeyPath = ""; });
            var ex = Assert.Throws<NetSuiteException>(() => settings.Validate());
            Assert.That(ex!.Message, Does.Contain("PrivateKeyPath").And.Contain("PrivateKey"));
        }

        [TestCase("http://1234567.suitetalk.api.netsuite.com")]
        [TestCase("http://example.com:5080")]
        [TestCase("http://192.168.0.10:5080")]
        [TestCase("1234567.suitetalk.api.netsuite.com")]
        [TestCase("ftp://1234567.suitetalk.api.netsuite.com")]
        [TestCase("ftp://localhost")]
        public void Validate_httpsでない(string url)
        {
            var settings = TestConnections.CreateSettings(e => e.ServiceUrl = url);
            var ex = Assert.Throws<NetSuiteException>(() => settings.Validate());
            Assert.That(ex!.Message, Does.Contain("https"));
        }

        //このマシンの中で動かすモックに限り http を許す
        [TestCase("http://localhost:5080")]
        [TestCase("http://localhost")]
        [TestCase("http://127.0.0.1:5080")]
        [TestCase("http://[::1]:5080")]
        public void Validate_ループバックのhttpは通る(string url)
        {
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.ServiceUrl = url).Validate());
        }

        [Test]
        public void 添付のキーを読み親の列の既定はinternalid()
        {
            var settings = NetSuiteConnectionSettings.FromDataSource(Source("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;" +
                "AttachmentFolderId= 100 ;AttachmentSavedSearchId=customsearch_files;AttachmentSearchFileColumn=file_internalid;AttachmentSearchFileNameColumn=file_name;" +
                "AttachmentSearchFileSizeColumn=file_documentsize;AttachmentSearchFileTypeColumn=file_filetype"))!;
            Assert.That((settings.AttachmentFolderId, settings.AttachmentSavedSearchId, settings.AttachmentSearchRecordColumn, settings.AttachmentSearchFileColumn,
                settings.AttachmentSearchFileNameColumn, settings.AttachmentSearchFileSizeColumn, settings.AttachmentSearchFileTypeColumn),
                Is.EqualTo(("100", "customsearch_files", "internalid", "file_internalid", "file_name", "file_documentsize", "file_filetype")));
            var other = NetSuiteConnectionSettings.FromDataSource(Source("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;AttachmentSearchRecordColumn=tranid"))!;
            Assert.That((other.AttachmentSearchRecordColumn, other.AttachmentFolderId, other.AttachmentSavedSearchId), Is.EqualTo(("tranid", "", "")));
        }

        [Test]
        public void Validate_添付の設定()
        {
            //どちらも無くてよい・フォルダだけ (足すだけ) でもよい
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.AttachmentFolderId = "100").Validate());
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => { e.AttachmentSavedSearchId = "123"; e.AttachmentSearchFileColumn = "f"; e.AttachmentSearchFileNameColumn = "n"; }).Validate());

            var folder = Assert.Throws<NetSuiteException>(() => TestConnections.CreateSettings(e => e.AttachmentFolderId = "../100").Validate());
            Assert.That(folder!.Message, Does.Contain("AttachmentFolderId"));
            var search = Assert.Throws<NetSuiteException>(() => TestConnections.CreateSettings(e => { e.AttachmentSavedSearchId = "a/b"; e.AttachmentSearchFileColumn = "f"; e.AttachmentSearchFileNameColumn = "n"; }).Validate());
            Assert.That(search!.Message, Does.Contain("AttachmentSavedSearchId"));
            var file = Assert.Throws<NetSuiteException>(() => TestConnections.CreateSettings(e => { e.AttachmentSavedSearchId = "123"; e.AttachmentSearchFileNameColumn = "n"; }).Validate());
            Assert.That(file!.Message, Does.Contain("AttachmentSearchFileColumn"));
            var name = Assert.Throws<NetSuiteException>(() => TestConnections.CreateSettings(e => { e.AttachmentSavedSearchId = "123"; e.AttachmentSearchFileColumn = "f"; }).Validate());
            Assert.That(name!.Message, Does.Contain("AttachmentSearchFileNameColumn"));
        }

        [Test]
        public void 接続のコンストラクタも検証する()
        {
            Assert.Throws<NetSuiteException>(() => new NetSuiteConnection(TestConnections.CreateSettings(e => e.ClientId = ""), new FakeNetSuite()));
        }

        [Test]
        public void Validate_タイムアウトの上限()
        {
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.TimeoutSeconds = int.MaxValue / 1000).Validate());
            var ex = Assert.Throws<NetSuiteException>(() => TestConnections.CreateSettings(e => e.TimeoutSeconds = int.MaxValue / 1000 + 1).Validate());
            Assert.That(ex!.Message, Does.Contain("TimeoutSeconds must be 2147483 or less."));
            //接続を作るときも HttpClient の ArgumentOutOfRangeException でなく NetSuiteException
            Assert.Throws<NetSuiteException>(() => new NetSuiteConnection(TestConnections.CreateSettings(e => e.TimeoutSeconds = int.MaxValue), new FakeNetSuite()));
            //接続文字列から読んだ値も同じ
            var settings = NetSuiteConnectionSettings.FromDataSource(Source("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;ClientId=c;CertificateId=cert-1;PrivateKey=k;TimeoutSeconds=2147484"))!;
            Assert.Throws<NetSuiteException>(() => settings.Validate());
        }

        [TestCase("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;CertificateId=cert-1;PrivateKey=k", "ClientId")]
        [TestCase("Provider=NetSuite;ServiceUrl=http://x.suitetalk.api.netsuite.com;ClientId=c;CertificateId=cert-1;PrivateKey=k", "ServiceUrl")]
        [TestCase("Provider=NetSuite;ServiceUrl=https://x.suitetalk.api.netsuite.com;ClientId=c;CertificateId=cert-1;PrivateKey=k;AttachmentFolderId=../1", "AttachmentFolderId")]
        public void FromDataSourcesも誤った設定は例外(string connectionString, string property)
        {
            var dataSources = new[]
            {
                new DataSource { Name = "Other", DataSourceType = DataSourceType.Connector, ConnectionString = "Provider=Other" },
                new DataSource { Name = "NS_Invalid", DataSourceType = DataSourceType.Connector, ConnectionString = connectionString },
            };
            var ex = Assert.Throws<NetSuiteException>(() => NetSuiteConnection.FromDataSources(dataSources));
            Assert.That(ex!.Message, Does.Contain("NS_Invalid").And.Contain(property));
            //何度呼んでも同じ (誤った設定の接続を覚えない)
            Assert.Throws<NetSuiteException>(() => NetSuiteConnection.FromDataSources(dataSources));
        }
    }
}
