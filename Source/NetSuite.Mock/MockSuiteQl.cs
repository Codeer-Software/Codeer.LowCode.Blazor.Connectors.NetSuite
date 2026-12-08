using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

namespace NetSuite.Mock
{
    /// <summary>SuiteQL として受け付けない・動かせない文。</summary>
    sealed class MockSqlException : Exception
    {
        public MockSqlException(string message) : base(message) { }
    }

    /// <summary>
    /// SuiteQL (Oracle の書き方) を SQLite で動かす。
    /// 文の形を確かめ (実物が断る形は断る: NUMTODSINTERVAL・派生表の中の order by・ROWNUM・派生表の日時の列の SYS_EXTRACT_UTC の一部の比較)、SQLite に無い書き方 (日時 + 日数の数) を書き換え、Oracle の関数 (TO_CHAR など) を SQLite の関数として足す。
    /// NUMTODSINTERVAL は実物と同じく受け付けない。
    /// 日付は 'YYYY-MM-DD'、日時は UTC の 'YYYY-MM-DD HH:MM:SS' の文字で持つ。SuiteQL の表はビューで読み、日時の列は連携用のユーザーの時刻帯の値に見せる
    /// (SYS_EXTRACT_UTC を通すと UTC)。
    /// </summary>
    static class MockSuiteQl
    {
        enum Kind { Space, Word, Quoted, Text, Number, Param, Symbol }

        record Token(Kind Kind, string Raw)
        {
            public bool IsWord(string word) => Kind == Kind.Word && string.Equals(Raw, word, StringComparison.OrdinalIgnoreCase);
            public bool IsSymbol(string symbol) => Kind == Kind.Symbol && Raw == symbol;
            public string Name => Kind == Kind.Quoted ? Raw[1..^1] : Raw;
            public bool IsIdentifier => Kind == Kind.Word || Kind == Kind.Quoted;
        }

        static List<Token> Tokenize(string sql)
        {
            var tokens = new List<Token>();
            var i = 0;
            while (i < sql.Length)
            {
                var c = sql[i];
                var start = i;
                if (char.IsWhiteSpace(c))
                {
                    while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
                    tokens.Add(new(Kind.Space, sql[start..i]));
                }
                else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    while (i < sql.Length && sql[i] != '\n') i++;
                    tokens.Add(new(Kind.Space, " "));
                }
                else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) throw new MockSqlException("Unterminated comment.");
                    i = end + 2;
                    tokens.Add(new(Kind.Space, " "));
                }
                else if (c == '\'' || c == '"')
                {
                    i++;
                    while (true)
                    {
                        if (sql.Length <= i) throw new MockSqlException(c == '\'' ? "Unterminated string literal." : "Unterminated quoted identifier.");
                        if (sql[i] == c)
                        {
                            if (i + 1 < sql.Length && sql[i + 1] == c) { i += 2; continue; }
                            i++;
                            break;
                        }
                        i++;
                    }
                    tokens.Add(new(c == '\'' ? Kind.Text : Kind.Quoted, sql[start..i]));
                }
                else if (char.IsAsciiDigit(c))
                {
                    while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] == '.')) i++;
                    tokens.Add(new(Kind.Number, sql[start..i]));
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$')) i++;
                    tokens.Add(new(Kind.Word, sql[start..i]));
                }
                else if (c == '?')
                {
                    i++;
                    tokens.Add(new(Kind.Param, "?"));
                }
                else
                {
                    var two = i + 1 < sql.Length ? sql.Substring(i, 2) : string.Empty;
                    if (two is "<=" or ">=" or "<>" or "!=" or "||")
                    {
                        i += 2;
                        tokens.Add(new(Kind.Symbol, two));
                    }
                    else
                    {
                        i++;
                        tokens.Add(new(Kind.Symbol, c.ToString()));
                    }
                }
            }
            return tokens;
        }

        static string Join(IEnumerable<Token> tokens) => string.Concat(tokens.Select(e => e.Raw));

        static int NextNonSpace(List<Token> tokens, int index)
        {
            for (var i = index; i < tokens.Count; i++) if (tokens[i].Kind != Kind.Space) return i;
            return -1;
        }

        static int PreviousNonSpace(List<Token> tokens, int index)
        {
            for (var i = index; 0 <= i; i--) if (tokens[i].Kind != Kind.Space) return i;
            return -1;
        }

        static int MatchingClose(List<Token> tokens, int open)
        {
            for (int i = open, depth = 0; i < tokens.Count; i++)
            {
                if (tokens[i].IsSymbol("(")) depth++;
                else if (tokens[i].IsSymbol(")") && --depth == 0) return i;
            }
            throw new MockSqlException("Unbalanced parentheses.");
        }

        //SuiteQL は、派生表 (取引の表) の日時の列を SYS_EXTRACT_UTC で包んで文の 2 か所以上に書き、そのうちの比較で相手が列 (別名.列) でないものを受け付けない
        //(実物で 400: select と where の「= SYS_EXTRACT_UTC(...)」「>= TO_DATE(...)」「in (...)」。
        //通るもの: 1 か所だけ・派生表でない表・like・is null・group by・別名.列 との比較。2026-12-01 に確かめた)
        static void CheckExtractUtcComparisons(List<Token> tokens)
        {
            var calls = new List<(int Start, int Close, string Argument)>();
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsWord("sys_extract_utc")) continue;
                var open = NextNonSpace(tokens, i + 1);
                if (open < 0 || !tokens[open].IsSymbol("(")) continue;
                var close = MatchingClose(tokens, open);
                calls.Add((i, close, string.Concat(tokens.Skip(open + 1).Take(close - open - 1).Where(e => e.Kind != Kind.Space).Select(e => e.Raw.ToLowerInvariant()))));
            }
            bool IsComparison(int index) => 0 <= index && (tokens[index].IsWord("in") || (tokens[index].Kind == Kind.Symbol && _comparisonSymbols.Contains(tokens[index].Raw)));
            //別名.列 (後ろに括弧が無い)
            bool IsPlainColumn(int index)
            {
                var dot = index < 0 ? -1 : NextNonSpace(tokens, index + 1);
                var column = dot < 0 ? -1 : NextNonSpace(tokens, dot + 1);
                var after = column < 0 ? -1 : NextNonSpace(tokens, column + 1);
                return 0 <= column && tokens[index].IsIdentifier && tokens[dot].IsSymbol(".") && tokens[column].IsIdentifier && !(0 <= after && tokens[after].IsSymbol("("));
            }
            //派生表の別名 (「) 別名」)
            bool IsDerivedAlias(string alias)
            {
                for (var i = 0; i < tokens.Count; i++)
                {
                    if (!tokens[i].IsSymbol(")")) continue;
                    var next = NextNonSpace(tokens, i + 1);
                    if (0 <= next && tokens[next].IsIdentifier && string.Equals(tokens[next].Name, alias, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            foreach (var (start, close, argument) in calls)
            {
                var dot = argument.IndexOf('.');
                if (dot < 0 || calls.Count(e => e.Argument == argument) < 2 || !IsDerivedAlias(argument[..dot])) continue;
                var after = NextNonSpace(tokens, close + 1);
                var before = PreviousNonSpace(tokens, start - 1);
                var rejected = (IsComparison(after) && (tokens[after].IsWord("in") || !IsPlainColumn(NextNonSpace(tokens, after + 1)))) ||
                    (IsComparison(before) && !IsPlainColumn(PreviousColumnStart(tokens, before)));
                if (rejected) throw new MockSqlException("SYS_EXTRACT_UTC of a derived table column cannot be compared with this expression.");
            }
        }

        //比較の記号の前の「別名.列」の先頭 (形が違えば -1)
        static int PreviousColumnStart(List<Token> tokens, int op)
        {
            var column = PreviousNonSpace(tokens, op - 1);
            var dot = column < 0 ? -1 : PreviousNonSpace(tokens, column - 1);
            var alias = dot < 0 ? -1 : PreviousNonSpace(tokens, dot - 1);
            return 0 <= alias && tokens[dot].IsSymbol(".") && tokens[column].IsIdentifier && tokens[alias].IsIdentifier ? alias : -1;
        }


        static readonly HashSet<string> _comparisonSymbols = new() { "=", "<>", "!=", "<", ">", "<=", ">=" };
        static readonly HashSet<string> _aggregateFunctions = new(StringComparer.OrdinalIgnoreCase) { "min", "max", "sum", "avg", "count", "distinct" };

        //SuiteQL は、長い文字の列の比較 (= / <> / 大小 / in。相手が値でも列でも)・group by・集計の関数を受け付けない
        //(実物で 400「無効またはサポートされていない検索」。通るもの: select・like / not like・is null・order by。2026-12-08 に確かめた)
        static void CheckLongTextColumns(List<Token> tokens, IReadOnlySet<string> longTextColumns)
        {
            static MockSqlException Rejected() => new("Invalid or unsupported search.");
            bool IsLongText(int i) => tokens[i].IsIdentifier && longTextColumns.Contains(tokens[i].Name);
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!IsLongText(i)) continue;
                //別名.列 の先頭
                var dot = PreviousNonSpace(tokens, i - 1);
                var start = 0 <= dot && tokens[dot].IsSymbol(".") ? PreviousNonSpace(tokens, dot - 1) : i;
                var previous = PreviousNonSpace(tokens, start - 1);
                var next = NextNonSpace(tokens, i + 1);
                if (0 <= previous && tokens[previous].Kind == Kind.Symbol && _comparisonSymbols.Contains(tokens[previous].Raw)) throw Rejected();
                if (0 <= next && tokens[next].Kind == Kind.Symbol && _comparisonSymbols.Contains(tokens[next].Raw)) throw Rejected();
                if (0 <= next && tokens[next].IsWord("in")) throw Rejected();
                if (0 <= next && tokens[next].IsWord("not") && NextNonSpace(tokens, next + 1) is var after and >= 0 && tokens[after].IsWord("in")) throw Rejected();
                //集計の関数の引数 (min(列)・count(distinct 列) など)
                if (0 <= previous && tokens[previous].IsWord("distinct")) throw Rejected();
                if (0 <= previous && tokens[previous].IsSymbol("(") && PreviousNonSpace(tokens, previous - 1) is var function and >= 0 && tokens[function].Kind == Kind.Word && _aggregateFunctions.Contains(tokens[function].Raw)) throw Rejected();
            }
            //group by の式
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsWord("group")) continue;
                var by = NextNonSpace(tokens, i + 1);
                if (by < 0 || !tokens[by].IsWord("by")) continue;
                for (int k = by + 1, depth = 0; k < tokens.Count; k++)
                {
                    if (tokens[k].IsSymbol("(")) depth++;
                    else if (tokens[k].IsSymbol(")") && --depth < 0) break;
                    else if (depth == 0 && (tokens[k].IsWord("having") || tokens[k].IsWord("order"))) break;
                    else if (IsLongText(k)) throw Rejected();
                }
            }
        }

        //index を囲むいちばん内側の開き括弧 (無ければ -1)
        static int EnclosingOpen(List<Token> tokens, int index)
        {
            var depth = 0;
            for (var i = index - 1; 0 <= i; i--)
            {
                if (tokens[i].IsSymbol(")")) depth++;
                else if (tokens[i].IsSymbol("("))
                {
                    if (depth == 0) return i;
                    depth--;
                }
            }
            return -1;
        }

        static int MatchingOpen(List<Token> tokens, int close)
        {
            for (int i = close, depth = 0; 0 <= i; i--)
            {
                if (tokens[i].IsSymbol(")")) depth++;
                else if (tokens[i].IsSymbol("(") && --depth == 0) return i;
            }
            throw new MockSqlException("Unbalanced parentheses.");
        }

        // ---------------------------------------------------------------- 文の確認と書き換え

        //from / join の表の後ろに来ても別名ではない語
        static readonly HashSet<string> _clauseWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "where", "join", "left", "right", "inner", "outer", "full", "cross", "natural", "on", "using", "group", "order", "having",
            "limit", "offset", "fetch", "union", "intersect", "minus", "except", "start", "connect",
        };

        /// <summary>
        /// SuiteQL を確かめて SQLite の SQL にする。? は順に @p0, @p1 ... になる。
        /// </summary>
        /// <param name="suiteQlTable">SuiteQL の表名 → それを読む SQLite のビュー (日時を連携用のユーザーの時刻帯で見せる)。読めない表なら null。</param>
        /// <param name="longTextColumns">長い文字の項目の列名。</param>
        internal static string Prepare(string query, int parameterCount, Func<string, string?> suiteQlTable, IReadOnlySet<string>? longTextColumns = null)
        {
            var tokens = Tokenize(query);
            var first = NextNonSpace(tokens, 0);
            if (first < 0 || !tokens[first].IsWord("select")) throw new MockSqlException("Only SELECT statements are supported.");
            if (tokens.Any(e => e.IsSymbol(";"))) throw new MockSqlException("Only a single statement is allowed.");
            //SuiteQL は NUMTODSINTERVAL を受け付けない (実物で 400。日時には日数の数を足す)
            if (tokens.Any(e => e.IsWord("numtodsinterval"))) throw new MockSqlException("NUMTODSINTERVAL is not supported.");
            CheckExtractUtcComparisons(tokens);
            if (longTextColumns is { Count: > 0 }) CheckLongTextColumns(tokens, longTextColumns);
            //SuiteQL は派生表 (括弧の中の select) の order by を受け付けない (実物で 400。分析関数の OVER (ORDER BY ...) は受け付ける)
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsWord("order")) continue;
                var by = NextNonSpace(tokens, i + 1);
                if (by < 0 || !tokens[by].IsWord("by")) continue;
                var open = EnclosingOpen(tokens, i);
                var head = open < 0 ? -1 : NextNonSpace(tokens, open + 1);
                if (0 <= head && tokens[head].IsWord("select")) throw new MockSqlException("ORDER BY in a subquery is not supported.");
            }

            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.IsIdentifier && (token.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) || token.Name.StartsWith("pragma_", StringComparison.OrdinalIgnoreCase)))
                    throw new MockSqlException($"Unknown identifier '{token.Name}'.");
                if (!(token.IsWord("from") || token.IsWord("join"))) continue;
                var next = NextNonSpace(tokens, i + 1);
                if (next < 0 || !tokens[next].IsIdentifier) continue;
                var after = NextNonSpace(tokens, next + 1);
                if (0 <= after && tokens[after].IsSymbol(".")) continue;
                var name = tokens[next].Name;
                var view = suiteQlTable(name) ?? throw new MockSqlException($"Record '{name}' was not found.");
                //表をビューに置き換える。別名が無ければ元の表名を別名にする (表名.列 の書き方がそのまま通る)
                var hasAlias = 0 <= after && (tokens[after].IsWord("as") || (tokens[after].IsIdentifier && !(tokens[after].Kind == Kind.Word && _clauseWords.Contains(tokens[after].Raw))));
                tokens[next] = new(Kind.Quoted, $"\"{view}\"");
                if (!hasAlias)
                {
                    tokens.Insert(next + 1, new(Kind.Space, " "));
                    tokens.Insert(next + 2, new(Kind.Quoted, $"\"{name}\""));
                    i = next + 2;
                }
            }
            //transaction (取引の表・transactionline の親への列) は SQLite の予約語なので引用符を付ける
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].IsWord("transaction")) tokens[i] = new(Kind.Quoted, "\"transaction\"");
            }

            var count = tokens.Count(e => e.Kind == Kind.Param);
            if (count != parameterCount)
                throw new MockSqlException($"The query has {count} parameter marker(s) but {parameterCount} parameter value(s) were given.");

            //ROWNUM は受け付けない (派生表を ROWNUM で絞る形は実物が断る。コネクターは出さず、上位 N 件は ROW_NUMBER() OVER (ORDER BY ...) で書く)
            if (tokens.Any(e => e.IsWord("rownum"))) throw new MockSqlException("ROWNUM is not supported.");
            tokens = RewriteIntervals(tokens);
            tokens = RewriteDisplayNames(tokens);
            tokens = AddOracleNullOrdering(tokens);

            var n = 0;
            return Join(tokens.Select(e => e.Kind == Kind.Param ? new Token(Kind.Word, "@p" + (n++).ToString(CultureInfo.InvariantCulture)) : e));
        }

        /// <summary>BUILTIN.DF (参照の表示名) の代わりに呼ぶ SQLite の関数の名前。引数は列名と値。</summary>
        internal const string DisplayNameFunction = "NS_BUILTIN_DF";

        //BUILTIN.DF(別名.列) / BUILTIN.DF(列) → NS_BUILTIN_DF('列', 別名.列)。ほかの形の引数はモックでは扱わない
        static List<Token> RewriteDisplayNames(List<Token> tokens)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsWord("BUILTIN")) continue;
                var dot = NextNonSpace(tokens, i + 1);
                var df = dot < 0 ? -1 : NextNonSpace(tokens, dot + 1);
                var open = df < 0 ? -1 : NextNonSpace(tokens, df + 1);
                if (open < 0 || !tokens[dot].IsSymbol(".") || !tokens[df].IsWord("DF") || !tokens[open].IsSymbol("(")) continue;
                var close = MatchingClose(tokens, open);
                var argument = tokens.Skip(open + 1).Take(close - open - 1).Where(e => e.Kind != Kind.Space).ToList();
                var isColumn = (argument.Count == 1 && argument[0].IsIdentifier) ||
                    (argument.Count == 3 && argument[0].IsIdentifier && argument[1].IsSymbol(".") && argument[2].IsIdentifier);
                if (close < 0 || !isColumn) throw new MockSqlException("BUILTIN.DF: the mock supports only a column as the argument.");
                var replaced = new List<Token> { new(Kind.Word, DisplayNameFunction), new(Kind.Symbol, "("), new(Kind.Text, "'" + argument[^1].Name.ToLowerInvariant().Replace("'", "''") + "'"), new(Kind.Symbol, ",") };
                replaced.AddRange(argument);
                replaced.Add(new(Kind.Symbol, ")"));
                tokens = tokens.Take(i).Concat(replaced).Concat(tokens.Skip(close + 1)).ToList();
                i += replaced.Count - 1;
            }
            return tokens;
        }

        //日数の数の分母 → 単位 (NS_ADD_INTERVAL に渡す)
        static readonly Dictionary<string, string> _perDayUnits = new() { ["1"] = "DAY", ["24"] = "HOUR", ["1440"] = "MINUTE", ["86400"] = "SECOND" };

        //(式 + ((n) / 1440)) → (NS_ADD_INTERVAL(式, 1, n, 'MINUTE'))。分母は 1 / 24 / 1440 / 86400 (日・時・分・秒)。
        //日時に日数の数を足す形 (Oracle の DATE + 数)。SQLite は整数の割り算をし、文字の日時に数を足せないので、日時への加算として動かす
        static List<Token> RewriteIntervals(List<Token> tokens)
        {
            for (var start = 0; ;)
            {
                var slash = -1;
                int innerOpen = -1, innerClose = -1, nOpen = -1, nClose = -1;
                for (var i = start; i < tokens.Count; i++)
                {
                    if (!tokens[i].IsSymbol("/")) continue;
                    var number = NextNonSpace(tokens, i + 1);
                    var close = number < 0 ? -1 : NextNonSpace(tokens, number + 1);
                    var prev = PreviousNonSpace(tokens, i - 1);
                    if (number < 0 || close < 0 || prev < 0 || tokens[number].Kind != Kind.Number || !_perDayUnits.ContainsKey(tokens[number].Raw) ||
                        !tokens[close].IsSymbol(")") || !tokens[prev].IsSymbol(")")) continue;
                    var open = MatchingOpen(tokens, prev);
                    var outer = PreviousNonSpace(tokens, open - 1);
                    if (outer < 0 || !tokens[outer].IsSymbol("(") || MatchingClose(tokens, outer) != close) continue;
                    slash = i;
                    innerOpen = outer;
                    innerClose = close;
                    nOpen = open;
                    nClose = prev;
                    break;
                }
                if (slash < 0) return tokens;

                //((n) / 分母) の前が + / -、後ろが外側の閉じ括弧で、外側の括弧の中に式があるときだけ日時への加算にする (それ以外は数の式のまま)
                var op = PreviousNonSpace(tokens, innerOpen - 1);
                var groupClose = NextNonSpace(tokens, innerClose + 1);
                var groupOpen = groupClose < 0 || !tokens[groupClose].IsSymbol(")") ? -1 : MatchingOpen(tokens, groupClose);
                if (op < 0 || !(tokens[op].IsSymbol("+") || tokens[op].IsSymbol("-")) || groupOpen < 0 || op <= groupOpen ||
                    NextNonSpace(tokens, groupOpen + 1) == op)
                {
                    start = slash + 1;
                    continue;
                }

                var unit = _perDayUnits[tokens[NextNonSpace(tokens, slash + 1)].Raw];
                var replacement = new List<Token> { new(Kind.Word, "NS_ADD_INTERVAL"), new(Kind.Symbol, "(") };
                replacement.AddRange(tokens.GetRange(groupOpen + 1, op - groupOpen - 1));
                replacement.Add(new(Kind.Symbol, ","));
                replacement.Add(new(Kind.Number, tokens[op].IsSymbol("+") ? "1" : "-1"));
                replacement.Add(new(Kind.Symbol, ","));
                replacement.Add(new(Kind.Symbol, "("));
                replacement.AddRange(tokens.GetRange(nOpen + 1, nClose - nOpen - 1));
                replacement.Add(new(Kind.Symbol, ")"));
                replacement.Add(new(Kind.Symbol, ","));
                replacement.Add(new(Kind.Text, $"'{unit}'"));
                replacement.Add(new(Kind.Symbol, ")"));
                tokens.RemoveRange(groupOpen + 1, innerClose - groupOpen);
                tokens.InsertRange(groupOpen + 1, replacement);
                start = 0;
            }
        }

        //Oracle の既定 (昇順は空値が最後・降順は空値が最初) に合わせる。SQLite は空値を最小として並べる
        static List<Token> AddOracleNullOrdering(List<Token> tokens)
        {
            var result = new List<Token>();
            for (var i = 0; i < tokens.Count; i++)
            {
                result.Add(tokens[i]);
                if (!tokens[i].IsWord("by")) continue;
                var order = PreviousNonSpace(tokens, i - 1);
                if (order < 0 || !tokens[order].IsWord("order")) continue;

                //並びの項目を、同じ深さの , で区切って読む (閉じ括弧・limit・文の終わりまで)
                var depth = 0;
                var item = new List<Token>();
                var j = i + 1;
                void FlushItem()
                {
                    var last = item.FindLastIndex(e => e.Kind != Kind.Space);
                    var hasNulls = item.Any(e => e.IsWord("nulls"));
                    if (0 <= last && !hasNulls)
                    {
                        var desc = item[last].IsWord("desc");
                        item.Insert(last + 1, new(Kind.Word, desc ? " NULLS FIRST" : " NULLS LAST"));
                    }
                    result.AddRange(item);
                    item.Clear();
                }
                for (; j < tokens.Count; j++)
                {
                    var t = tokens[j];
                    if (t.IsSymbol("(")) depth++;
                    else if (t.IsSymbol(")"))
                    {
                        if (depth == 0) break;
                        depth--;
                    }
                    else if (depth == 0 && (t.IsWord("limit") || t.IsWord("offset") || t.IsWord("fetch"))) break;
                    if (depth == 0 && t.IsSymbol(","))
                    {
                        FlushItem();
                        result.Add(t);
                        continue;
                    }
                    item.Add(t);
                }
                FlushItem();
                i = j - 1;
            }
            return result;
        }

        // ---------------------------------------------------------------- 実行

        internal class QueryResult
        {
            public List<List<(string Key, string Value)>> Items { get; } = new();
            public long TotalResults { get; set; }
        }

        internal static QueryResult Execute(SqliteConnection db, string sql, List<string?> parameters, int limit, int offset)
        {
            var result = new QueryResult();
            try
            {
                using (var count = db.CreateCommand())
                {
                    count.CommandText = $"select count(*) from ({sql})";
                    Bind(count, parameters);
                    result.TotalResults = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using var command = db.CreateCommand();
                command.CommandText = $"{sql} limit {limit} offset {offset}";
                Bind(command, parameters);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var row = new List<(string, string)>();
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        //null の列はキーごと省く
                        if (reader.IsDBNull(i)) continue;
                        row.Add((reader.GetName(i).ToLowerInvariant(), MockValues.ToResultText(reader.GetValue(i))));
                    }
                    result.Items.Add(row);
                }
            }
            catch (SqliteException e)
            {
                throw new MockSqlException(e.Message);
            }
            catch (MockSqlFunctionException e)
            {
                throw new MockSqlException(e.Message);
            }
            return result;
        }

        static void Bind(SqliteCommand command, List<string?> parameters)
        {
            for (var i = 0; i < parameters.Count; i++)
                command.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), (object?)parameters[i] ?? DBNull.Value);
        }

        // ---------------------------------------------------------------- Oracle の関数

        sealed class MockSqlFunctionException : Exception
        {
            public MockSqlFunctionException(string message) : base(message) { }
        }

        /// <param name="sessionOffset">連携用のユーザーの時刻帯の UTC からの差 (日時の列のビューと SYS_EXTRACT_UTC が使う)。</param>
        internal static void RegisterFunctions(SqliteConnection db, Func<TimeSpan> sessionOffset)
        {
            //日時の列は UTC で持ち、SuiteQL にはビューで連携用のユーザーの時刻帯の値として見せる。SYS_EXTRACT_UTC はそれを UTC に戻す。
            //時刻帯は途中で変えられるので、決まった値を返す関数 (deterministic) にしない
            db.CreateFunction<object?, object?>(SessionTimeFunction, v => ShiftDateTime(v, sessionOffset(), SessionTimeFunction), false);
            db.CreateFunction<object?, object?>("SYS_EXTRACT_UTC", v => ShiftDateTime(v, -sessionOffset(), "SYS_EXTRACT_UTC"), false);
            //FROM_TZ(日時, 'UTC'): UTC の日時を、日時の列と比べられる値 (連携用のユーザーの時刻帯の値) にする。時刻帯は 'UTC' だけ
            db.CreateFunction<object?, object?, object?>("FROM_TZ", (v, zone) => Convert.ToString(zone, CultureInfo.InvariantCulture) == "UTC"
                ? ShiftDateTime(v, sessionOffset(), "FROM_TZ") : throw new MockSqlFunctionException($"FROM_TZ: time zone '{zone}' is not supported."), false);
            db.CreateFunction<object?, object?>("TO_TIMESTAMP", v => ToDate(v, null), true);
            db.CreateFunction<object?, object?, object?>("TO_TIMESTAMP", (v, f) => ToDate(v, f), true);
            db.CreateFunction<object?, object?>("TO_CHAR", v => ToChar(v, null), true);
            db.CreateFunction<object?, object?, object?>("TO_CHAR", (v, f) => ToChar(v, f), true);
            db.CreateFunction<object?, object?>("TO_DATE", v => ToDate(v, null), true);
            db.CreateFunction<object?, object?, object?>("TO_DATE", (v, f) => ToDate(v, f), true);
            db.CreateFunction<object?, object?>("TRUNC", v => Trunc(v, null), true);
            db.CreateFunction<object?, object?, object?>("TRUNC", (v, f) => Trunc(v, f), true);
            db.CreateFunction<object?, object?, object?>("ADD_MONTHS", (v, n) => AddMonths(v, n), true);
            db.CreateFunction<object?, object?, object?, object?, object?>("NS_ADD_INTERVAL", (v, sign, n, unit) => AddInterval(v, sign, n, unit), true);
            db.CreateFunction<object?, object?, object?>("NVL", (a, b) => IsNull(a) ? b : a, true);
        }

        /// <summary>UTC の日時の文字を連携用のユーザーの時刻帯の値にする関数 (SuiteQL のビューの中だけで使う)。</summary>
        internal const string SessionTimeFunction = "NS_SESSION_TIME";

        static object? ShiftDateTime(object? value, TimeSpan offset, string function)
        {
            if (IsNull(value)) return null;
            return DateTimeText(GetDate(value, function).Add(offset));
        }

        static bool IsNull(object? value) => value == null || value is DBNull;

        static bool TryGetDate(object? value, out DateTime date)
        {
            date = default;
            return value is string text && DateTime.TryParseExact(text, new[] { MockValues.DateFormat, MockValues.DateTimeFormat, "yyyy-MM-dd'T'HH:mm:ss" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        static DateTime GetDate(object? value, string function)
            => TryGetDate(value, out var date) ? date : throw new MockSqlFunctionException($"{function}: '{value}' is not a date.");

        static string DateTimeText(DateTime value) => value.ToString(MockValues.DateTimeFormat, CultureInfo.InvariantCulture);

        static double GetNumber(object? value, string function)
        {
            return value switch
            {
                long l => l,
                double d => d,
                string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
                _ => throw new MockSqlFunctionException($"{function}: '{value}' is not a number."),
            };
        }

        //Oracle の書式 (YYYY-MM-DD HH24:MI:SS など) → .NET の書式
        static (string Format, bool HasTime) ConvertFormat(string oracle, string function)
        {
            var sb = new StringBuilder();
            var hasTime = false;
            var i = 0;
            bool Take(string part)
            {
                if (string.Compare(oracle, i, part, 0, part.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
                i += part.Length;
                return true;
            }
            while (i < oracle.Length)
            {
                if (Take("YYYY")) sb.Append("yyyy");
                else if (Take("HH24")) { sb.Append("HH"); hasTime = true; }
                else if (Take("HH12") || Take("HH")) { sb.Append("hh"); hasTime = true; }
                else if (Take("MI")) { sb.Append("mm"); hasTime = true; }
                else if (Take("SS")) { sb.Append("ss"); hasTime = true; }
                else if (Take("MM")) sb.Append("MM");
                else if (Take("DD")) sb.Append("dd");
                else if (Take("YY")) sb.Append("yy");
                else if (oracle[i] is '-' or '/' or ':' or ' ' or '.' or ',')
                {
                    sb.Append('\\').Append(oracle[i]);
                    i++;
                }
                else throw new MockSqlFunctionException($"{function}: the format '{oracle}' is not supported by the mock.");
            }
            return (sb.ToString(), hasTime);
        }

        static object? ToChar(object? value, object? format)
        {
            if (IsNull(value)) return null;
            if (TryGetDate(value, out var date))
            {
                if (IsNull(format)) return value is string s && s.Length == 10 ? date.ToString(MockValues.DateFormat, CultureInfo.InvariantCulture) : DateTimeText(date);
                return date.ToString(ConvertFormat(Convert.ToString(format, CultureInfo.InvariantCulture)!, "TO_CHAR").Format, CultureInfo.InvariantCulture);
            }
            return MockValues.ToResultText(value!);
        }

        static object? ToDate(object? value, object? format)
        {
            if (IsNull(value)) return null;
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            if (IsNull(format))
            {
                if (TryGetDate(text, out var d)) return text.Length == 10 ? d.ToString(MockValues.DateFormat, CultureInfo.InvariantCulture) : DateTimeText(d);
                throw new MockSqlFunctionException($"TO_DATE: '{text}' is not a date.");
            }
            var (net, hasTime) = ConvertFormat(Convert.ToString(format, CultureInfo.InvariantCulture)!, "TO_DATE");
            if (!DateTime.TryParseExact(text, net, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new MockSqlFunctionException($"TO_DATE: '{text}' does not match the format '{format}'.");
            return hasTime ? DateTimeText(date) : date.ToString(MockValues.DateFormat, CultureInfo.InvariantCulture);
        }

        static object? Trunc(object? value, object? format)
        {
            if (IsNull(value)) return null;
            if (value is long or double)
            {
                var digits = IsNull(format) ? 0 : (int)GetNumber(format, "TRUNC");
                var number = GetNumber(value, "TRUNC");
                var scale = Math.Pow(10, digits);
                var truncated = Math.Truncate(number * scale) / scale;
                return value is long && digits >= 0 ? (object)(long)truncated : truncated;
            }
            var date = GetDate(value, "TRUNC");
            var unit = IsNull(format) ? "DD" : Convert.ToString(format, CultureInfo.InvariantCulture)!.ToUpperInvariant();
            DateTime result = unit switch
            {
                "DD" or "DDD" or "J" => date.Date,
                "HH" or "HH12" or "HH24" => new DateTime(date.Year, date.Month, date.Day, date.Hour, 0, 0),
                "MI" => new DateTime(date.Year, date.Month, date.Day, date.Hour, date.Minute, 0),
                "IW" => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
                "MM" or "MON" or "MONTH" or "RM" => new DateTime(date.Year, date.Month, 1),
                "Q" => new DateTime(date.Year, (date.Month - 1) / 3 * 3 + 1, 1),
                "YYYY" or "YEAR" or "SYYYY" or "SYEAR" or "YYY" or "YY" or "Y" => new DateTime(date.Year, 1, 1),
                _ => throw new MockSqlFunctionException($"TRUNC: the unit '{unit}' is not supported by the mock."),
            };
            return DateTimeText(result);
        }

        static object? AddMonths(object? value, object? months)
        {
            if (IsNull(value) || IsNull(months)) return null;
            var date = GetDate(value, "ADD_MONTHS");
            var n = (int)Math.Truncate(GetNumber(months, "ADD_MONTHS"));
            var result = date.AddMonths(n);
            //Oracle: 月の最終日は、結果の月の最終日になる
            if (date.Day == DateTime.DaysInMonth(date.Year, date.Month))
                result = new DateTime(result.Year, result.Month, DateTime.DaysInMonth(result.Year, result.Month)).Add(date.TimeOfDay);
            return DateTimeText(result);
        }

        static object? AddInterval(object? value, object? sign, object? amount, object? unit)
        {
            if (IsNull(value) || IsNull(amount)) return null;
            var n = GetNumber(amount, "date arithmetic") * GetNumber(sign, "date arithmetic");
            var name = Convert.ToString(unit, CultureInfo.InvariantCulture)?.ToUpperInvariant();
            var perDay = name switch
            {
                "DAY" => 1d,
                "HOUR" => 24d,
                "MINUTE" => 1440d,
                "SECOND" => 86400d,
                _ => throw new MockSqlFunctionException($"date arithmetic: the unit '{unit}' is not supported."),
            };
            //数に足したときは数の足し算 (Oracle の 数 + 数)
            if (value is long or double) return GetNumber(value, "date arithmetic") + n / perDay;
            var date = GetDate(value, "date arithmetic");
            TimeSpan span = name switch
            {
                "DAY" => TimeSpan.FromDays(n),
                "HOUR" => TimeSpan.FromHours(n),
                "MINUTE" => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(n),
            };
            return DateTimeText(date.Add(span));
        }
    }
}
