using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DataIO.Db.Connectors;
using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Designer.Views.Windows;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Designer
{
    public static class NetSuiteDesignerInitializer
    {
        const string Prefix = "Codeer.LowCode.Blazor.Connectors.NetSuite.Designer.SpecDocs.";

        static DesignerEnvironment? _environment;

        static bool IsJapanese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        /// <summary>
        /// NetSuite のモジュールを設計するための AI 用の仕様ドキュメントを登録し、添付のフィールド (画面用パッケージ) を使えるようにする (ai-refresh が _specs/NetSuite.md に書き出す)。
        /// デザイナのアプリの OnStartup で、base.OnStartup(e) より前に呼ぶ。
        /// これを呼ぶと、<see cref="CreateDbAccessor"/> の IDbAccessor は NetSuite の表の定義を、プロジェクトのメタ情報のファイルから読む
        /// (NetSuite に取りに行くのは Tools のメニューで更新したときだけ。headless の CLI でも同じ)。
        /// </summary>
        public static void Initialize(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            //添付のフィールドをツールボックスに出す (デザインを読む前にアセンブリを読み込む)
            NetSuiteFieldsInitializer.Initialize();
            var assembly = typeof(NetSuiteDesignerInitializer).Assembly;
            foreach (var name in assembly.GetManifestResourceNames()
                         .Where(e => e.StartsWith(Prefix, StringComparison.Ordinal) && e.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(e => e, StringComparer.Ordinal))
            {
                SpecDocCatalog.RegisterEmbedded(assembly, name);
            }
        }

        /// <summary>
        /// メニュー Tools &gt; NetSuite のメタ情報を更新 を足す。デザイナのアプリの OnStartup で、base.OnStartup(e) の後に呼ぶ。
        /// </summary>
        public static void Setup(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            designerEnvironment.AddMainMenu(() => UpdateMetadata(designerEnvironment), "Tools",
                IsJapanese ? "NetSuite のメタ情報を更新" : "Update NetSuite Metadata");
        }

        /// <summary>
        /// デザイナ用の IDbAccessor (IDbAccessorFactory の実装で使う)。NetSuite 以外のデータソースは inner が受け持つ。
        /// NetSuite の表の定義はプロジェクトのメタ情報のファイル (サーバー専用ファイル) から読む。プロジェクトを開いていなければ inner をそのまま返す。
        /// </summary>
        public static IDbAccessor CreateDbAccessor(IDbAccessor inner, IEnumerable<DataSource> dataSources)
        {
            var directory = GetProjectDirectory();
            if (string.IsNullOrEmpty(directory)) return inner;
            var metadataFile = NetSuiteMetadataFile.FromProject(directory);
            return new ConnectorDbAccessor(inner, NetSuiteConnection.FromDataSources(dataSources).Select(e => new NetSuiteConnector(e, metadataFile)).ToArray());
        }

        static string? GetProjectDirectory()
        {
            if (_environment == null) return null;
            try
            {
                return _environment.CurrentFileDirectory;
            }
            catch (NullReferenceException)
            {
                //プロジェクトを開いていない
                return null;
            }
        }

        //更新の間は進み具合の画面 (モーダル) を出して、ほかの操作をさせない。画面から中止できる
        static void UpdateMetadata(DesignerEnvironment environment)
        {
            try
            {
                var directory = GetProjectDirectory();
                if (string.IsNullOrEmpty(directory)) return;

                var connections = NetSuiteConnection.FromDataSources(environment.GetDesignerSettings().DataSources);
                if (connections.Count == 0)
                {
                    environment.ShowToast(IsJapanese ? "NetSuite のデータソースがありません。" : "There is no NetSuite data source.", false);
                    return;
                }

                var window = new NetSuiteMetadataUpdateWindow(connections, directory, IsJapanese);
                window.ShowDialog();

                //データソースが複数あると、途中で止めても先に終えた分のファイルは書き換わっている
                if (window.UpdatedCount != 0) environment.RefreshDatabase();
                if (window.Error != null) MessageWindow.Show(window.Error.Message, "Error");
                else if (window.IsCanceled) environment.ShowToast(IsJapanese ? "NetSuite のメタ情報の更新を中止しました。" : "Updating NetSuite metadata was canceled.", false);
                else environment.ShowToast(IsJapanese ? "NetSuite のメタ情報を更新しました。" : "NetSuite metadata has been updated.", true);
            }
            catch (Exception e)
            {
                MessageWindow.Show(e.Message, "Error");
            }
        }
    }
}
