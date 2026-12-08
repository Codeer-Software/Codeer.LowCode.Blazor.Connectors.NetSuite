namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>
    /// メタ情報の更新 (<see cref="NetSuiteMetadataFile.UpdateAsync"/>) の進み具合。レコード種別を 1 つ読み終えるたびに 1 回知らせ、
    /// 全部読み終えた後は、項目を SuiteQL で確かめる間 (<see cref="IsCheckingFields"/>) も知らせる。
    /// </summary>
    public sealed class NetSuiteMetadataProgress
    {
        internal NetSuiteMetadataProgress(string dataSourceName, int completed, int total, string? recordType, bool isCheckingFields = false)
        {
            DataSourceName = dataSourceName;
            Completed = completed;
            Total = total;
            RecordType = recordType;
            IsCheckingFields = isCheckingFields;
        }

        /// <summary>
        /// レコード種別を読み終えて、項目を SuiteQL で確かめている (SuiteQL に列が無い項目と長い文字の項目を見分ける)。
        /// このときの <see cref="Completed"/> / <see cref="Total"/> は確かめる問い合わせのまとまりの数で、<see cref="RecordType"/> は null。
        /// </summary>
        public bool IsCheckingFields { get; }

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
