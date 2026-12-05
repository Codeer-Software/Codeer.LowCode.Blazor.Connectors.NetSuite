using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest.Harness
{
    /// <summary>
    /// テスト 1 つ分の一時フォルダ: 空のデザインプロジェクト (NetSuite のデータソースだけ) と、その場で作った鍵。
    /// </summary>
    public sealed class DesignProject : IDisposable
    {
        public const string DataSourceName = "NetSuite";

        public string Root { get; }
        public string Directory { get; }
        public string ProjectFile => Path.Combine(Directory, "app.clprj");

        /// <summary>Source フォルダ (Source/&lt;テスト&gt;/bin/&lt;構成&gt;/&lt;TFM&gt;/ から 4 つ上)。</summary>
        public static string SourceDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        //メタ情報のファイルはプロジェクトのサーバー専用ファイル
        public string MetadataFile => Path.Combine(Directory, "ServerFiles", $"netsuite.{DataSourceName}.metadata.json");
        public string FolderName => Path.GetFileName(Directory);

        public DesignProject(string serviceUrl)
        {
            Root = Path.Combine(Path.GetTempPath(), "NetSuiteDesignerTest", Guid.NewGuid().ToString("N"));
            Directory = Path.Combine(Root, "App");
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var folder in new[] { "Modules", "PageFrames", "Enums", "Resources" })
                System.IO.Directory.CreateDirectory(Path.Combine(Directory, folder));

            //コネクターが JWT の署名に使う鍵 (モックは署名を確かめない)。プロジェクトの外に置く
            var keyPath = Path.Combine(Root, "test-key.pem");
            using (var rsa = RSA.Create(2048)) File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());

            //Versions は Example/Design と同じにする (無いと、開くときにデザインの移行のモーダルが出る)
            var example = JsonNode.Parse(File.ReadAllText(Path.Combine(SourceDirectory, "Example", "Design", "app.clprj")))!;
            WriteJson("app.clprj", new JsonObject
            {
                ["OmitDefaultValues"] = true,
                ["Versions"] = example["Versions"]!.DeepClone(),
            });
            WriteJson("designer.settings.json", new JsonObject
            {
                ["DataSources"] = new JsonArray(new JsonObject
                {
                    ["Name"] = DataSourceName,
                    ["DataSourceType"] = "Connector",
                }),
                ["FileStorageNames"] = new JsonArray(),
            });
            ConnectionString = $"Provider=NetSuite;ServiceUrl={serviceUrl};ClientId=mock-client;CertificateId=mock-cert;PrivateKeyPath={keyPath}";
            WriteConnectionString(ConnectionString);
        }

        /// <summary>モックへの正しい接続文字列。</summary>
        public string ConnectionString { get; }

        /// <summary>designer.settings.Development.json の NetSuite の接続文字列を書く (誤った接続文字列の確認)。</summary>
        public void WriteConnectionString(string connectionString)
            => WriteJson("designer.settings.Development.json", new JsonObject
            {
                ["ConnectionStrings"] = new JsonObject
                {
                    [DataSourceName] = connectionString,
                },
            });

        /// <summary>NetSuite のデータソースの表を使うモジュール (Id のフィールドだけ) を Modules に書く (デザイナを開く前に呼ぶ)。</summary>
        public void WriteModule(string moduleName, string tableName)
            => WriteJson(Path.Combine("Modules", moduleName + ".mod.json"), new JsonObject
            {
                ["Name"] = moduleName,
                ["DataSourceName"] = DataSourceName,
                ["DbTable"] = tableName,
                ["Fields"] = new JsonArray(new JsonObject
                {
                    ["DbColumn"] = "id",
                    ["Name"] = "Id",
                    ["TypeFullName"] = "Codeer.LowCode.Blazor.Repository.Design.IdFieldDesign",
                }),
            });

        void WriteJson(string name, JsonNode node)
            => File.WriteAllText(Path.Combine(Directory, name), node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        /// <summary>前回開いていたタブの復元を止める。</summary>
        public void CleanIdeState()
        {
            var ide = Path.Combine(Directory, ".ide");
            if (System.IO.Directory.Exists(ide)) System.IO.Directory.Delete(ide, true);
        }

        public void Dispose()
        {
            try
            {
                if (System.IO.Directory.Exists(Root)) System.IO.Directory.Delete(Root, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
