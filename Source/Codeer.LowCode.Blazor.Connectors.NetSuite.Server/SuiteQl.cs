using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>読み出しの結果の 1 列。</summary>
    class SuiteQlResultColumn
    {
        /// <summary>本体に返す行の中の位置 (<see cref="Codeer.LowCode.Blazor.DataIO.Connectors.ConnectorSelectQuery.Columns"/> の番号)。集計の列では使わない。</summary>
        public int Index { get; init; }
        /// <summary>SuiteQL の結果での列名 (文で付けた別名。結果は名前をキーに返る)。</summary>
        public string SourceName { get; init; } = string.Empty;
        /// <summary>結果の種類。レコードの項目ならその種類、最小・最大・日付の丸めの式は中の項目から決まる種類。それ以外の式は null。</summary>
        public NetSuiteFieldKind? Kind { get; init; }
        /// <summary>件数・合計などの集計の式。</summary>
        public bool IsNumericExpression { get; init; }
        /// <summary>明細の列 (<see cref="NetSuiteFieldKind.Sublist"/>) の定義。SuiteQL では読まず、行ごとに REST で読む。</summary>
        public NetSuiteFieldDefinition? Sublist { get; init; }
        /// <summary>REST で読む項目 (SuiteQL に列が無い項目) の定義。SuiteQL では読まず、行ごとに REST で読む。</summary>
        public NetSuiteFieldDefinition? RestField { get; init; }
    }

    class SuiteQlSelect
    {
        public string Sql { get; init; } = string.Empty;
        public List<string> Parameters { get; init; } = new();
        /// <summary>読む行数 (ページ)。null なら全部。</summary>
        public int? Limit { get; init; }
        public int Offset { get; init; }
        /// <summary>本体に返す 1 行の値の数 (明細・添付の列を含む)。</summary>
        public int ColumnCount { get; init; }
        /// <summary>SuiteQL の結果から返す列 (明細の列は除く)。</summary>
        public List<SuiteQlResultColumn> Columns { get; init; } = new();
        /// <summary>明細の列。行ごとに <see cref="Table"/> のレコードを REST で読んで値にする。</summary>
        public List<SuiteQlResultColumn> Sublists { get; init; } = new();
        /// <summary>REST で読む項目の列 (SuiteQL に列が無い項目)。行ごとに <see cref="Table"/> のレコードを REST で読んで値にする (明細の列と同じ読み出しを使う)。</summary>
        public List<SuiteQlResultColumn> RestColumns { get; init; } = new();
        /// <summary>添付ファイルの仮想の列 (<see cref="NetSuiteFieldKind.Attachments"/>)。読んだ行の全部を 1 回の保存検索で引き当てる。</summary>
        public List<SuiteQlResultColumn> Attachments { get; init; } = new();
        /// <summary>主表のレコード名 (REST のレコード名)。</summary>
        public string Table { get; init; } = string.Empty;
        /// <summary>SuiteQL の結果での主表の internal ID の列名 (明細・REST で読む項目・添付の列があるとき)。</summary>
        public string IdSourceName { get; init; } = string.Empty;
        /// <summary>文が読む列 (レコード名・列名・SuiteQL で読む表)。文が失敗したとき、SuiteQL に無い列を見つけるのに使う。</summary>
        public List<SuiteQlSourceColumn> SourceColumns { get; init; } = new();
    }

    /// <summary>読み出しの文が使う列。</summary>
    class SuiteQlSourceColumn
    {
        /// <summary>レコード名 (メタ情報の名前。明細の表はその名前)。</summary>
        public string Record { get; init; } = string.Empty;
        public string Column { get; init; } = string.Empty;
        /// <summary>SuiteQL で実際に読む表 (取引は transaction、主の行から読む列と明細の表は transactionline)。</summary>
        public string SqlTable { get; init; } = string.Empty;
        /// <summary>SuiteQL で実際に読む列 (ほとんどは <see cref="Column"/> と同じ。取引のヘッダの一部は名前が違う)。</summary>
        public string SqlColumn { get; init; } = string.Empty;
    }

    /// <summary>
    /// SuiteQL の決まりごと (日付の書式・名前の検査・取引の表の読み替え・符号が逆の列・値のリテラル)。文を組み立てるのは <see cref="SuiteQlBuilder"/>。
    /// </summary>
    static class SuiteQl
    {
        internal const string DateFormat = "YYYY-MM-DD";
        internal const string DateTimeFormat = "YYYY-MM-DD HH24:MI:SS";
        internal const string DateFormatNet = "yyyy-MM-dd";
        internal const string DateTimeFormatNet = "yyyy-MM-dd HH:mm:ss";
        /// <summary>
        /// 日時の値を UTC の時点にする。日時の列は表の定義で IsUtcInstant (UTC の時点) と宣言しているので、値は UTC として扱う。
        /// 本体が渡す Kind は経路で混ざる (DateTimeOffset からの変換は Local になる) ので、Local だけ UTC に直し、Unspecified と Utc は区別しない。条件の値と書く値で同じ扱い。
        /// </summary>
        internal static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;

        /// <summary>REST の日時の書式 (UTC)。</summary>
        internal const string RestDateTimeFormatNet = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        internal static bool IsIdentifier(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (!(char.IsAsciiLetter(text[0]) || text[0] == '_')) return false;
            return text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        }

        // ---------------------------------------------------------------- 符号の読み替え (明細の表・取引のヘッダ)

        //明細の表の列のうち、SuiteQL の transactionline の値が REST の明細の値と符号が逆になるもの (明細の表の親 → 列)。
        //実物で REST の明細と行ごとに突き合わせて、逆だと確かめた取引・列だけを載せる (2026-11-27)。
        //確かめて同じだったもの: この 4 つの取引の rate・クレジットメモと受領の quantity など。値が無くて確かめられなかった列 (quantitybilled など) は載せない
        static readonly Dictionary<string, HashSet<string>> _reversedLineColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            ["salesorder"] = new(StringComparer.OrdinalIgnoreCase) { "quantity", "amount", "grossamt", "tax1amt" },
            ["invoice"] = new(StringComparer.OrdinalIgnoreCase) { "quantity", "amount", "grossamt", "tax1amt" },
            ["estimate"] = new(StringComparer.OrdinalIgnoreCase) { "quantity", "amount", "grossamt", "tax1amt" },
            ["opportunity"] = new(StringComparer.OrdinalIgnoreCase) { "quantity", "amount", "grossamt", "tax1amt" },
        };

        //取引のヘッダの金額のうち、SuiteQL の transaction の値が REST のヘッダの値と符号が逆になるもの (取引 → 列)。
        //実物で REST と取引ごとに突き合わせて、全部逆だと確かめた取引・列だけを載せる (2026-11-27)。
        //確かめて同じだったもの: 受注・請求書・見積・商談・仕入先クレジット。発注は取引によって同じものと逆のものがあり、決まりが分からないので載せない (値をそのまま返す)
        static readonly Dictionary<string, HashSet<string>> _reversedHeaderColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            ["vendorbill"] = new(StringComparer.OrdinalIgnoreCase) { "total", "taxtotal" },
            ["creditmemo"] = new(StringComparer.OrdinalIgnoreCase) { "total", "taxtotal" },
        };

        /// <summary>取引のヘッダのその列が、SuiteQL では REST と符号が逆か (読むときに符号を戻す列)。</summary>
        internal static bool IsReversedHeaderColumn(NetSuiteRecordDefinition definition, string column)
            => definition.LineParent == null && _reversedHeaderColumns.TryGetValue(definition.Name, out var columns) && columns.Contains(column);

        /// <summary>取引の明細のその列が、SuiteQL では REST と符号が逆か。</summary>
        internal static bool IsReversedLineColumn(string parent, string column)
            => _reversedLineColumns.TryGetValue(parent, out var columns) && columns.Contains(column);

        /// <summary>明細の表のその列が、SuiteQL では REST と符号が逆か (読むときに符号を戻す列)。</summary>
        internal static bool IsReversedLineColumn(NetSuiteRecordDefinition definition, string column)
            => definition.LineParent != null && _reversedLineColumns.TryGetValue(definition.LineParent, out var columns) && columns.Contains(column);

        // ---------------------------------------------------------------- 取引のレコード

        //REST のレコード名 → SuiteQL の transaction 表の type の値
        static readonly Dictionary<string, string> _transactionTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["salesorder"] = "SalesOrd",
            ["invoice"] = "CustInvc",
            ["purchaseorder"] = "PurchOrd",
            ["estimate"] = "Estimate",
            ["journalentry"] = "Journal",
            ["creditmemo"] = "CustCred",
            ["vendorbill"] = "VendBill",
            ["cashsale"] = "CashSale",
            ["customerpayment"] = "CustPymt",
            ["vendorpayment"] = "VendPymt",
            ["itemfulfillment"] = "ItemShip",
            ["itemreceipt"] = "ItemRcpt",
            ["returnauthorization"] = "RtnAuth",
            ["vendorcredit"] = "VendCred",
            ["customerdeposit"] = "CustDep",
            ["opportunity"] = "Opprtnty",
            //2026-11-20 に足したもの (種別の値は公開の記事の一覧。REST のレコード名との対応は実物で確かめていない)
            ["transferorder"] = "TrnfrOrd",
            ["workorder"] = "WorkOrd",
            ["workorderissue"] = "WOIssue",
            ["workordercompletion"] = "WOCompl",
            ["workorderclose"] = "WOClose",
            ["assemblybuild"] = "Build",
            ["assemblyunbuild"] = "Unbuild",
            ["inventoryadjustment"] = "InvAdjst",
            ["inventorytransfer"] = "InvTrnfr",
            ["inventorycount"] = "InvCount",
            ["bintransfer"] = "BinTrnfr",
            ["binworksheet"] = "BinWksht",
            ["expensereport"] = "ExpRept",
            ["customerrefund"] = "CustRfnd",
            ["depositapplication"] = "DepAppl",
            ["deposit"] = "Deposit",
            ["check"] = "Check",
            ["creditcardcharge"] = "CardChrg",
            ["vendorreturnauthorization"] = "VendAuth",
            ["purchaserequisition"] = "PurchReq",
            ["blanketpurchaseorder"] = "BlankOrd",
            ["purchasecontract"] = "PurchCon",
            ["requestforquote"] = "Rfq",
            ["vendorprepayment"] = "VPrep",
            ["vendorprepaymentapplication"] = "VPrepApp",
        };

        /// <summary>取引のレコードなら transaction 表の type の値。取引でなければ null。</summary>
        internal static string? GetTransactionType(string recordType) => _transactionTypes.TryGetValue(recordType, out var type) ? type : null;

        //取引 → transactionline の行 (mainline・taxline でない行) がそのまま行になる明細の REST 名。
        //品目の明細と経費の明細の両方を持つ取引 (発注・仕入請求など) は、transactionline で 2 つを分ける条件を確かめていないので入れない。
        //仕訳 (journalentry) は mainline の付き方を確かめていないので入れない
        static readonly Dictionary<string, string> _lineSublists = new(StringComparer.OrdinalIgnoreCase)
        {
            ["salesorder"] = "item",
            ["invoice"] = "item",
            ["estimate"] = "item",
            ["creditmemo"] = "item",
            ["cashsale"] = "item",
            ["returnauthorization"] = "item",
            ["opportunity"] = "item",
            ["itemfulfillment"] = "item",
            ["itemreceipt"] = "item",
            ["transferorder"] = "item",
        };

        /// <summary>明細の表を作る明細 (transactionline の行がその明細の行になるもの) の REST 名。無ければ null。</summary>
        internal static string? GetLineSublist(string recordType)
            => GetTransactionType(recordType) != null && _lineSublists.TryGetValue(recordType, out var sublist) ? sublist : null;

        //取引のヘッダの項目のうち、SuiteQL の transaction 表に列が無い (department)・列はあるが値が入らない (location) もので、
        //取引の主の行 (transactionline の mainline = 'T'。取引に 1 行) が値を持つもの (取引 → 列)。
        //実物で、主の行が取引にちょうど 1 行あることと、その値が REST のヘッダの値と一致することを確かめた取引・列だけを載せる (2026-11-27・作成元と残りの取引の部門は 2026-12-08)。
        //値の入った取引が無くて確かめられなかった列 (class など) と取引 (仕入請求など)、主の行が 1 行でない取引 (仕訳) は載せない。
        //作成元 (createdfrom) は、主の行に値があるのに REST が返さない取引 (見積・受注など) があるので、値の入った取引で一致した取引だけ
        static readonly Dictionary<string, HashSet<string>> _mainLineColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            ["salesorder"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location" },
            ["invoice"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location", "createdfrom" },
            ["estimate"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location" },
            ["opportunity"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location" },
            ["purchaseorder"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["creditmemo"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location", "createdfrom" },
            ["itemreceipt"] = new(StringComparer.OrdinalIgnoreCase) { "department", "location", "createdfrom" },
            ["customerdeposit"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["customerpayment"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["depositapplication"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["inventoryadjustment"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["inventorytransfer"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
            ["purchaserequisition"] = new(StringComparer.OrdinalIgnoreCase) { "department" },
        };

        //取引のヘッダの項目のうち、SuiteQL の transaction 表での列の名前が REST の項目の名前と違うもの (取引 → REST の項目 → transaction の列)。
        //実物で、値の入った取引の値が REST のヘッダの値と一致することを確かめた取引・列だけを載せる (2026-12-08)。
        //営業担当 = employee、受注・発注の状態 = status (1 文字の符号)、請求書の入金済み・残額 = 取引の通貨での額
        static readonly Dictionary<string, Dictionary<string, string>> _headerColumnNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["salesorder"] = new(StringComparer.OrdinalIgnoreCase) { ["salesrep"] = "employee", ["orderstatus"] = "status" },
            ["invoice"] = new(StringComparer.OrdinalIgnoreCase) { ["salesrep"] = "employee", ["amountpaid"] = "foreignamountpaid", ["amountremaining"] = "foreignamountunpaid" },
            ["estimate"] = new(StringComparer.OrdinalIgnoreCase) { ["salesrep"] = "employee" },
            ["opportunity"] = new(StringComparer.OrdinalIgnoreCase) { ["salesrep"] = "employee" },
            ["creditmemo"] = new(StringComparer.OrdinalIgnoreCase) { ["salesrep"] = "employee" },
            ["purchaseorder"] = new(StringComparer.OrdinalIgnoreCase) { ["orderstatus"] = "status" },
        };

        /// <summary>取引のヘッダの項目の、SuiteQL の transaction 表での列の名前。REST の項目の名前と同じなら null。</summary>
        internal static string? GetHeaderColumnName(string recordType, string column)
            => _headerColumnNames.TryGetValue(recordType, out var names) && names.TryGetValue(column, out var name) ? name : null;

        /// <summary>取引のヘッダの項目のうち、取引の主の行 (transactionline の mainline = 'T') から読む列。無ければ null。</summary>
        internal static HashSet<string>? GetMainLineColumns(string recordType) => _mainLineColumns.TryGetValue(recordType, out var columns) ? columns : null;

        /// <summary>値を SuiteQL に書く。文字は ? (値は parameters へ)、数値・真偽・日付は決まった書式のリテラル。本体は空の値を渡さない (空の判定は is null で来る)。</summary>
        internal static string ValueToSql(object value, List<string> parameters)
        {
            switch (value)
            {
                case bool b:
                    return b ? "'T'" : "'F'";
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    return Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case DateOnly date:
                    return $"TO_DATE('{date.ToString(DateFormatNet, CultureInfo.InvariantCulture)}', '{DateFormat}')";
                case DateTime dateTime:
                    return $"TO_DATE('{dateTime.ToString(DateTimeFormatNet, CultureInfo.InvariantCulture)}', '{DateTimeFormat}')";
                case DateTimeOffset dateTimeOffset:
                    return $"TO_DATE('{dateTimeOffset.UtcDateTime.ToString(DateTimeFormatNet, CultureInfo.InvariantCulture)}', '{DateTimeFormat}')";
                default:
                    parameters.Add(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                    return "?";
            }
        }
    }
}
