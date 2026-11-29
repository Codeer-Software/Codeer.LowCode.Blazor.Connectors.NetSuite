namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>メタ情報の更新 (<see cref="NetSuiteMetadataFile.UpdateAsync"/>) の進み具合。レコード種別を 1 つ読み終えるたびに 1 回知らせる。</summary>
    public sealed class NetSuiteMetadataProgress
    {
        internal NetSuiteMetadataProgress(string dataSourceName, int completed, int total, string? recordType)
        {
            DataSourceName = dataSourceName;
            Completed = completed;
            Total = total;
            RecordType = recordType;
        }

        /// <summary>更新しているデータソースの名前。</summary>
        public string DataSourceName { get; }

        /// <summary>読み終えたレコード種別の数。</summary>
        public int Completed { get; }

        /// <summary>レコード種別の数 (アカウントの全部)。</summary>
        public int Total { get; }

        /// <summary>いま読み終えたレコード種別の名前。数が分かっただけの最初の知らせでは null。</summary>
        public string? RecordType { get; }
    }
}
