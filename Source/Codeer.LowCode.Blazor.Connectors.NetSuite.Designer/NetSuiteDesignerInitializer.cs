using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Designer.Views.Windows;
using Codeer.LowCode.Blazor.SystemSettings;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Globalization;
using System.Reflection;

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
        /// これを呼ぶと、<see cref="CreateConnectors"/> のコネクターは NetSuite の表の定義を、プロジェクトのメタ情報のファイルから読む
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
            designerEnvironment.AddCustomDesignCheckHandler(() => CheckMetadata(designerEnvironment));
            designerEnvironment.AddCustomDesignCheckHandler(() => CheckRestColumnsInList(designerEnvironment));
        }

        //デザインチェックの指摘の番号 (発行クラスごとに固定。一度公開したら変えない・欠番は再利用しない)
        const int CodeRestColumnInList = 1;

        //一覧のレイアウトが読むフィールドに REST で読む列 (SuiteQL に列が無い項目) があると、行ごとに NetSuite を 1 回呼ぶ。
        //動くが遅くなるので知らせる (分かったうえで置くなら、その一覧のレイアウトで抑止できる)
        static List<DesignCheckInfo> CheckRestColumnsInList(DesignerEnvironment environment)
        {
            var result = new List<DesignCheckInfo>();
            if (string.IsNullOrEmpty(GetProjectDirectory())) return result;
            var modules = environment.GetDesignData().Modules.ToList();
            foreach (var dataSource in environment.GetDesignerSettings().DataSources)
            {
                if (ReadSettings(dataSource, out _) == null) continue;
                //手で直したファイルで同じ名前の表が 2 つあれば先のもの (メタ情報の読み方と同じ)
                var restColumns = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var table in environment.GetDbInfo(dataSource.Name))
                {
                    restColumns.TryAdd(table.Name, table.Columns.Where(c => c.RawDbTypeName?.StartsWith(NetSuiteConnector.RestColumnTypePrefix, StringComparison.Ordinal) == true)
                        .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
                }
                foreach (var module in modules.Where(e => e.DataSourceName == dataSource.Name))
                {
                    if (string.IsNullOrEmpty(module.DbTable) || !restColumns.TryGetValue(module.DbTable, out var columns) || columns.Count == 0) continue;
                    var restFields = module.Fields.Where(field => GetDbColumns(field).Any(columns.Contains)).Select(field => field.Name).ToHashSet();
                    if (restFields.Count == 0) continue;
                    foreach (var (name, layout) in module.ListLayouts)
                    {
                        var hits = GetReadFields(module, layout).Where(restFields.Contains).Distinct().OrderBy(e => e, StringComparer.Ordinal).ToList();
                        if (hits.Count == 0) continue;
                        result.Add(new LayoutDesignCheckInfo
                        {
                            Location = new() { Module = module.Name, LayoutType = ModuleLayoutType.List, Layout = name },
                            Code = DesignCheckCode.Create(typeof(NetSuiteDesignerInitializer), CodeRestColumnInList),
                            Message = IsJapanese
                                ? $"一覧のレイアウトに、NetSuite が REST でしか返さない項目のフィールド ({string.Join(", ", hits)}) があります。一覧の行ごとに NetSuite を 1 回呼ぶので、件数が多いと遅くなります。詳細のレイアウトだけに置くか、承知のうえで置くならこの指摘を抑止してください。"
                                : $"The list layout has field(s) that NetSuite returns only through REST ({string.Join(", ", hits)}). NetSuite is called once for each row of the list, so a long list becomes slow. Place them only on a detail layout, or suppress this message if this is intended.",
                        });
                    }
                }
            }
            return result;
        }

        //フィールドが保存する列の名前 ([DbColumn] の付いたプロパティの値)
        static IEnumerable<string> GetDbColumns(FieldDesignBase field)
            => field.GetType().GetProperties().Where(e => e.GetCustomAttribute<DbColumnAttribute>() != null && e.PropertyType == typeof(string))
                .Select(e => e.GetValue(field) as string).Where(e => !string.IsNullOrEmpty(e))!;

        //一覧のレイアウトが読むフィールド (本体が一覧の読み出しで選ぶ列と同じ: セルのフィールド・データだけのフィールド・セルに出す詳細のレイアウトのフィールド)
        static IEnumerable<string> GetReadFields(ModuleDesign module, ListLayoutDesign layout)
        {
            var cells = layout.Elements.SelectMany(e => e).ToList();
            foreach (var cell in cells) if (!string.IsNullOrEmpty(cell.FieldName)) yield return cell.FieldName;
            foreach (var field in layout.DataOnlyFields) yield return field;
            foreach (var cell in cells)
            {
                if (string.IsNullOrEmpty(cell.DetailLayoutName) || !module.DetailLayouts.TryGetValue(cell.DetailLayoutName, out var detail)) continue;
                foreach (var field in detail.Layout.GetDescendantLayouts<FieldLayoutDesign>()) yield return field.FieldName;
                foreach (var field in detail.DataOnlyFields) yield return field;
            }
        }

        //メタ情報が無い (表が 1 つも読めない) NetSuite のデータソースを使うモジュールがあれば、直し方を伝える
        //(本体のチェックは「テーブルが存在しません」とだけ言うので、何をすればよいかが分からない)
        static List<DesignCheckInfo> CheckMetadata(DesignerEnvironment environment)
        {
            var result = new List<DesignCheckInfo>();
            if (string.IsNullOrEmpty(GetProjectDirectory())) return result;
            var used = environment.GetDesignData().Modules.ToList().Select(e => e.DataSourceName).ToHashSet();
            foreach (var dataSource in environment.GetDesignerSettings().DataSources)
            {
                var settings = ReadSettings(dataSource, out var error);
                if (!used.Contains(dataSource.Name)) continue;
                if (error != null) { result.Add(CreateSettingsError(dataSource.Name, error)); continue; }
                if (settings == null) continue;
                if (0 < environment.GetDbInfo(dataSource.Name).Count) continue;
                result.Add(new AppSettingsDesignCheckInfo
                {
                    Message = IsJapanese
                        ? $"NetSuite のデータソース '{dataSource.Name}' のメタ情報がありません。メニューの Tools > NetSuite のメタ情報を更新 を実行してください。"
                        : $"There is no NetSuite metadata for the data source '{dataSource.Name}'. Run Tools > Update NetSuite Metadata.",
                });
            }
            return result;
        }

        //データソースの設定を読む。NetSuite のデータソースでなければ null。接続文字列が誤っていれば null を返し、error に理由 (検証の文言。API キー・パスワード・鍵は入らない)
        static NetSuiteConnectionSettings? ReadSettings(DataSource dataSource, out string? error)
        {
            error = null;
            try
            {
                var settings = NetSuiteConnectionSettings.FromDataSource(dataSource);
                //必須の項目・URL などの検証も通す (接続を作ると検証される)
                if (settings != null) NetSuiteConnection.FromDataSources([dataSource]);
                return settings;
            }
            catch (NetSuiteException e)
            {
                error = e.Message;
                return null;
            }
        }

        static DesignCheckInfo CreateSettingsError(string dataSourceName, string error)
            => new AppSettingsDesignCheckInfo
            {
                Message = IsJapanese
                    ? $"NetSuite のデータソース '{dataSourceName}' の接続文字列に誤りがあります: {error}"
                    : $"The connection string of the NetSuite data source '{dataSourceName}' is invalid: {error}",
            };

        //接続文字列が誤っているデータソースは飛ばす (例外にするとプロジェクトを開いた時点でデザイナが止まる。誤りはデザインチェックとメタ情報の更新で伝える)
        static List<NetSuiteConnection> GetValidConnections(IEnumerable<DataSource> dataSources)
        {
            var list = new List<NetSuiteConnection>();
            foreach (var dataSource in dataSources)
            {
                if (ReadSettings(dataSource, out _) != null) list.AddRange(NetSuiteConnection.FromDataSources([dataSource]));
            }
            return list;
        }

        /// <summary>
        /// デザイナ用のコネクター (IDbAccessorFactory の実装で DbAccessor の Connectors に渡す)。NetSuite のデータソースごとに 1 つ。
        /// NetSuite の表の定義はプロジェクトのメタ情報のファイル (サーバー専用ファイル) から読む。プロジェクトを開いていなければ空の配列を返す。
        /// </summary>
        public static IDataSourceConnector[] CreateConnectors(IEnumerable<DataSource> dataSources)
        {
            var directory = GetProjectDirectory();
            if (string.IsNullOrEmpty(directory)) return [];
            var metadataFile = NetSuiteMetadataFile.FromProject(directory);
            return GetValidConnections(dataSources).Select(e => new NetSuiteConnector(e, metadataFile)).ToArray();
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
