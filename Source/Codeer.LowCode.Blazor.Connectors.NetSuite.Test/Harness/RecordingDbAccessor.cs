using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DbAccess;
using System.Data.Common;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness
{
    /// <summary>
    /// テストの DbAccessor。SQL のデータソースは持たず、コネクターだけを受け持つ。
    /// SQL の接続を開こうとしたこと (SQL の実行はどれも GetConnection を通る) を "GetConnection:データソース" で記録する (接続は例外になる)。
    /// </summary>
    public class RecordingDbAccessor : DbAccessor
    {
        public RecordingDbAccessor() : base([]) { }

        //表の定義は、テストごと (アクセサごと) に持つ (既定はプロセスで共有するので、モックのデータを変えたテストに前のテストの定義が残る)
        readonly DbTableDefinitionCache _tableDefinitions = new();
        public override DbTableDefinitionCache? DbTableDefinitionCache => _tableDefinitions;

        /// <summary>SQL の接続を開こうとした呼び出し。</summary>
        public List<string> SqlCalls { get; } = new();

        public override DbConnection GetConnection(string dataSourceName)
        {
            SqlCalls.Add($"{nameof(GetConnection)}:{dataSourceName}");
            return base.GetConnection(dataSourceName);
        }
    }
}
