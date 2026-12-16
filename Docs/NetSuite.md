# NetSuite コネクター

Oracle NetSuite のレコードを、Elaphos のデータソースとして扱うためのライブラリです。
モジュールを NetSuite のレコードに結び付けると、いつもの一覧・検索・詳細・保存の操作がそのまま NetSuite の読み書きになります。
URL・JSON・SQL を手で書く必要はありません。

- 一覧・検索・件数: SuiteQL (REST Query Service)
- 作成・更新・削除: REST Record Service
- 認証: OAuth 2.0 Client Credentials (証明書を使う M2M)

> この版は NetSuite の実アカウントでの動作確認がまだ済んでいません (HTTP の偽物を相手にしたテストだけ)。
> 実アカウントで使う前に、検証用のアカウントで動作を確かめてください。

実アカウントが無いうちは、手元で動く NetSuite のモックで、モジュールの作成から一覧・集計・保存までを試せます ([NetSuiteMock.md](NetSuiteMock.md))。

## 使い方の流れ

1. NetSuite 側で連携用の設定をする
2. アプリとデザイナに NetSuite のデータソースを書く
3. アプリとデザイナにコネクターを組み込む (1 行ずつ)
4. デザイナで NetSuite のメタ情報 (レコードの定義) を取り込む
5. デザイナで、DB のテーブルと同じ手順で NetSuite のレコードからモジュールを作る
6. デザインを配る (メタ情報のファイルもデザインと一緒に配られる)

アプリのログインに NetSuite のアカウントを使うこともできます (下の「NetSuite のアカウントでログインする」)。

## 1. NetSuite 側の準備

- **機能を有効にする**: REST Web Services、OAuth 2.0、SuiteAnalytics Workbook
- **インテグレーションレコードを作る**: Client Credentials (Machine to Machine) Grant を有効にし、Scope に REST Web Services を選ぶ。Client ID を控える
- **証明書を登録する**: 鍵のペアを作り、公開側の証明書を OAuth 2.0 Client Credentials (M2M) Setup に登録する (インテグレーション・Entity・ロールを選ぶ)。Certificate ID を控える
- **ロールの権限**: REST Web Services、Log in using OAuth 2.0 Access Tokens、SuiteAnalytics Workbook と、扱うレコードの権限。管理者ロールは使わず、必要な権限だけを持つロールを用意する

NetSuite で実行される主体は、ここで選んだ Entity とロールです。アプリにログインした利用者ごとの権限は、モジュールの権限設定で決めます。
NetSuite のアカウントでログインした人の読み書きを、その人の NetSuite のロールの権限で行うこともできます (下の「ログインした人の権限で読み書きする」)。

Sandbox の M2M の設定は本番からコピーされず、Sandbox を更新すると消えます。更新のたびに設定し直してください。

## 2. データソース

アプリの `appsettings.json` とデザイナの設定の DataSources に、DB と同じ並びで書きます。`ConnectionString` を `Provider=NetSuite;` で始めたものが NetSuite のデータソースです。

```json
{
  "DataSources": [
    {
      "Name": "NetSuite",
      "DataSourceType": "Connector",
      "ConnectionString": "Provider=NetSuite;ServiceUrl=https://1234567.suitetalk.api.netsuite.com;ClientId=xxxxxxxx;CertificateId=xxxxxxxx;PrivateKeyPath=C:\\keys\\netsuite.pem"
    }
  ]
}
```

`DataSourceType` は `Connector` (DB ではないデータソース) にします。

| キー | 必須 | 内容 |
|---|---|---|
| `Provider` | ○ | `NetSuite` |
| `ServiceUrl` | ○ | アカウント固有の SuiteTalk の URL。NetSuite の Setup › Company › Company Information › Company URLs で確かめる。リダイレクトには従わないので、確かめた URL をそのまま書きます |
| `ClientId` | ○ | インテグレーションレコードの Client ID |
| `CertificateId` | ○ | 証明書を登録したときの Certificate ID |
| `PrivateKeyPath` | △ | 秘密鍵 (PEM) のファイルのパス |
| `PrivateKey` | △ | 秘密鍵 (PEM) の本文。改行は `\n` と書ける。`PrivateKeyPath` とどちらか |
| `Algorithm` | | トークン要求の署名方式。`PS256` (既定) / `PS384` / `PS512` / `ES256` / `ES384` / `ES512`。鍵の種類に合わせる |
| `Scope` | | トークンの scope。既定 `rest_webservices` |
| `TimeoutSeconds` | | 1 回の要求のタイムアウト (秒)。既定 100。2147483 まで (超えると設定のエラー) |
| `MaxConcurrency` | | NetSuite へ同時に出す要求の上限。既定 4。NetSuite の同時実行の枠はほかの連携と共有なので控えめにする |
| `MaxRows` | | 件数を絞らない読み出しで受け取る行の上限。既定 10000。超えるとエラーになる |
| `AttachmentFolderId` | | 取引の添付ファイル: 足したファイルを登録する File Cabinet のフォルダの internal ID (数字)。無ければファイルを足せない |
| `AttachmentSavedSearchId` | | 取引の添付ファイル: 付いているファイルを読む保存検索の ID (`customsearch_...` か internal ID)。無ければ一覧・ダウンロード・外すができない (足すだけ) |
| `AttachmentSearchRecordColumn` | | 保存検索の結果で、取引の internal ID の列の名前。既定 `internalid` |
| `AttachmentSearchFileColumn` | △ | 保存検索の結果で、ファイルの internal ID の列の名前。保存検索を書いたら必須 |
| `AttachmentSearchFileNameColumn` | △ | 保存検索の結果で、ファイル名の列の名前。保存検索を書いたら必須 |
| `AttachmentSearchFileSizeColumn` | | 保存検索の結果で、ファイルの大きさの列の名前 (書けば画面に大きさが出る) |
| `AttachmentSearchFileTypeColumn` | | 保存検索の結果で、ファイルの種類の列の名前 |

秘密鍵は DB の接続文字列と同じ扱いにしてください (デザインのファイルやリポジトリに入れない。運用環境では環境変数やシークレットストアから渡す)。

## 3. 組み込み

| プロジェクト | パッケージ |
|---|---|
| アプリ (サーバー) | `Codeer.LowCode.Blazor.Connectors.NetSuite.Server` |
| デザイナ | `Codeer.LowCode.Blazor.Connectors.NetSuite.Designer` |
| アプリ (画面。取引の添付ファイルを使うときだけ) | `Codeer.LowCode.Blazor.Connectors.NetSuite` |

### アプリ (サーバー)

`ModuleDataIO` に渡す `DbAccessor` の `Connectors` に、NetSuite のコネクター (`NetSuiteConnector`) を渡します。

```csharp
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;

var metadataFile = NetSuiteMetadataFile.FromDeployedDesign(SystemConfig.Instance.DesignFileDirectory);
DbAccess = new DbAccessor(SystemConfig.Instance.DataSources)
{
    Connectors = NetSuiteConnection.FromDataSources(SystemConfig.Instance.DataSources).Select(e => new NetSuiteConnector(e, metadataFile)).ToArray(),
};
ModuleDataIO = new CustomizedModuleDataIO(Design.DesignData, this, DbAccess, TemporaryFileManager);
```

### デザイナ

`IDbAccessorFactory` の実装で `DbAccessor` の `Connectors` にコネクターを渡します。

```csharp
using Codeer.LowCode.Blazor.Connectors.NetSuite.Designer;

public class DbAccessorFactory : IDbAccessorFactory
{
    public IDbAccessor Create(DataSource[] dataSources)
        => new DbAccessor(dataSources) { Connectors = NetSuiteDesignerInitializer.CreateConnectors(dataSources) };
}
```

デザイナのアプリの `OnStartup` に 2 行足します。

```csharp
protected override void OnStartup(StartupEventArgs e)
{
    NetSuiteDesignerInitializer.Initialize(DesignerEnvironment);   //base.OnStartup より前
    base.OnStartup(e);
    NetSuiteDesignerInitializer.Setup(DesignerEnvironment);        //base.OnStartup の後
}
```

NetSuite 以外のデータソースは、`DbAccessor` がこれまでどおり処理します。

組み込んだデザイナの見本は [Source/Example/LowCodeApp.Designer](../Source/Example/LowCodeApp.Designer) にあります (`App.xaml.cs` と `DbAccessorFactory.cs`)。

`NetSuiteMetadataFile.FromDeployedDesign` には、デザインの配置先 (App.zip のあるフォルダ) を渡します。

### メタ情報はファイルから読む

デザイナもアプリも、NetSuite のレコードの定義 (メタ情報) を、デザインのプロジェクトの `ServerFiles/netsuite.<データソース名>.metadata.json` から読みます。
プロジェクトを開くたび・アプリの実行中に NetSuite へ定義を取りに行くことはありません。

- **取り込み・更新**: デザイナのメニュー **Tools > NetSuite のメタ情報を更新**。NetSuite のアカウントのレコードの定義を全部取り直し、続けて全部の項目を SuiteQL で確かめて (下の「使えない項目・制限のある項目」)、ファイルに保存します
  (レコードと項目が多いと 10 分ほどかかります)。
  更新の間は進み具合の画面 (読み終えたレコード種別の数と名前、続けて確かめた項目のまとまりの数) が出て、デザイナのほかの操作はできません。「キャンセル」で中止でき、中止するとファイルは前のままです。
  最初の 1 回と、NetSuite 側でレコードや項目を足した・変えたときに実行してください。ファイルが無いうちは、NetSuite のレコードはデザイナに出ません
- **ファイルが無いとき**: NetSuite のデータソースを使うモジュールがあるのにメタ情報のファイルが無い (レコードが 1 つも読めない) と、デザインチェックにモジュールごとの「テーブル … が存在しません」と一緒に
  「NetSuite のデータソース '<データソース名>' のメタ情報がありません。メニューの Tools > NetSuite のメタ情報を更新 を実行してください。」が出ます。メニューで更新すれば、どちらの指摘も消えます。
  この案内はデータソースごとに 1 件で、位置の欄は空です (ダブルクリックすると全体設定のタブが開きます)
- **接続文字列が誤っているとき** (必須の項目が無い・書き方の誤りなど): デザイナはそのままプロジェクトを開けます (開いたときに「データベース '<データソース名>' へ接続できません。」のトーストが出て、そのデータソースの表は出ません)。デザインチェックに
  「NetSuite のデータソース '<データソース名>' の接続文字列に誤りがあります: <理由>」が出ます (理由は誤っている項目と書き方。パスワード・API キー・鍵などの秘密は出ません)。このときメタ情報の案内は出ません。
  メニューの更新も同じ理由のエラーのメッセージになります。接続文字列を直してから更新してください
- **取り込むレコード**: SuiteQL で読めるレコード (データソースのロールで読めるもの) と、下の「取引のレコード」の一覧にある取引、その取引の明細の表です。
  ロールで読めないレコード・一覧に無い取引は入りません。名前は REST のレコード名の小文字です
- **中身**: レコードと項目の名前・型と、項目を確かめた結果の印だけです。接続の情報や鍵は入りません。デザインのファイルと一緒にリポジトリへ入れておけば、
  NetSuite に接続できない環境 (鍵を持たない人・オフライン) でもデザインできます
- **アプリ**: ファイルはデザインと一緒に App.zip に入って配られ、アプリはそれを読みます (画面へ送るデザインには入りません)。
  メタ情報を更新したら、デザインを配り直してください。ファイルに無いレコードを使うモジュールは、「メタ情報を更新してデザインを配り直す」ように言うエラーになります
- このファイルは手で書き換えません

## 4. モジュールを作る

デザイナのデータソースに NetSuite のレコードが、DB のテーブルと同じように並びます。テーブルからモジュールを作るのと同じ手順で作れます。

| モジュールの設定 | NetSuite では |
|---|---|
| DataSourceName | NetSuite のデータソース名 |
| DbTable | レコードの種別 (`customer` など) |
| フィールドの DbColumn | 項目名を小文字にしたもの (`companyName` → `companyname`) |
| Id フィールド | DbColumn は `id` (NetSuite の internal ID)。手入力にしない |

### 項目とフィールドの対応

| NetSuite の項目 | 列の型 | フィールド |
|---|---|---|
| 文字列 | 文字列 | TextField |
| チェックボックス | 真偽 | BooleanField |
| 整数 | 整数 | NumberField |
| 小数・通貨 | 数値 | NumberField |
| 日付 | 日付 | DateField |
| 日時 | 日時 | DateTimeField (SaveAsUtc をオンにする) |
| ほかのレコード・選択肢への参照 | 文字列 (相手の internal ID) | LinkField / SelectField / IdField |
| 固定の選択肢 (選べる値がメタデータに並んでいる項目) | 文字列 (選択肢の値) | SelectField (候補は Enum) |

- 参照の項目の値は相手の internal ID です。相手のレコードのモジュールを作って LinkField で結べば、表示名での表示・検索ができます (相手のレコードもメタ情報に入っている必要があります)。
- 固定の選択肢の項目は、選べる値がメタ情報のファイルの項目の `Choices` に入ります (`[{"Value": "_pDF"}, ...]`)。
  メタデータには表示名が無いので、Enum を作って値ごとに表示名を書き、SelectField の候補にその Enum を選んでください。
  保存では選んだ値を送ります。値が NetSuite の選択肢に無ければ、保存は NetSuite のエラーになります
- 読み取り専用の項目 (作成日時など。メタデータで読み取り専用と書かれている項目) は、メタ情報のファイルの項目に `"ReadOnly": true` が入ります。
  新規では送りません (値があっても無視します)。更新でその項目を変えると、NetSuite に送る前にエラーになります。画面ではフィールドを読み取り専用にしてください
- 明細 (サブリスト) は親のレコードの列 1 つになります (下記)。住所などのサブレコード・複数選択の項目は列になりません。
- 使う項目だけをフィールドにしてください。フィールドにしていない項目は読みも書きもしません。
- NetSuite で必須の項目は、必須の列として見えます。デザイナでフィールドを作ると必須が提案されます。
  足りないまま保存すると NetSuite が確かめてエラーになります。
- カスタムレコードはレコードとして、カスタム項目 (レコード・取引・取引の明細・品目などに足した項目) は標準の項目と同じに列として並びます。名前は NetSuite の ID (`custentity…`・`custbody…`・`custcol…`・`customrecord…` など) です。

### 使えない項目・制限のある項目

メタ情報の更新は、全部の項目を SuiteQL で確かめ、結果をメタ情報のファイルに印として書きます (0.1.2 から)。

- **REST で読む項目** (ファイルの項目に `"NotInSuiteQl": true`。デザイナの列の型名が `REST …`): NetSuite の画面や REST にはあっても、SuiteQL には列が無い項目です。
  NetSuite が表示のときに計算する値 (顧客の残高・取引の小計など)・取引の住所を展開した項目・値を保存しない設定のカスタム項目などがこれに当たります。
  SuiteQL での場所が REST と違う取引の項目のうち、次のものはコネクターが読み替えるので、ふつうの項目と同じに使えます (検索・並べ替え・集計もできます)。これ以外は REST で読む項目になります。
  部門 (受注・請求書・見積・商談・発注・クレジットメモ・受領・前受金・入金・前受金の充当・在庫調整・在庫移動・購買依頼)、場所 (受注・請求書・見積・商談・クレジットメモ・受領)、
  営業担当 (受注・請求書・見積・商談・クレジットメモ)、状態 `orderStatus` (受注・発注)、入金済みの額と残額 (請求書)、作成元 (請求書・クレジットメモ・受領)
  - 表示と保存はできます。読むときは、行ごとにレコードを REST で 1 回読みます。詳細では 1 回増えるだけですが、**一覧に置くと行の数だけ NetSuite を呼ぶので遅くなります**。
    一覧のレイアウトに置くと、デザインチェックが「行ごとに NetSuite を 1 回呼ぶので遅くなります」と指摘します。承知のうえで置くなら、出力の一覧でその指摘を抑止してください (抑止は一覧のレイアウトごと)。この指摘はデザイナの画面のデザインチェックに出ます (コマンドラインの `check` には出ません)
  - 検索条件・並べ替え・集計・ほかのモジュールとの結び付き (LinkField を結ぶ列・LinkField の相手の列・リンク越しの表示) には使えず、エラーになります。参照の項目 (値は相手の internal ID) も LinkField でなく TextField などに結んでください。一覧の見出しでの並べ替えもできません
  - NetSuite が決める値 (計算値) は、書いても変わりません。画面ではフィールドを読み取り専用にしてください
  - ワークフローでロックされた取引など、REST がレコードの読み出しを断る取引では、値は空になります
  - このような取引の明細は SuiteQL から読みます。そのとき SuiteQL に列が無い行の項目は、メタ情報の印を使って始めから外します (0.1.2 までは、アプリを起動して最初にそういう取引を開いたときに項目を 1 つずつ確かめていたため、最初の 1 回だけ数十秒かかることがありました)
  - 明細の表 (`<取引>_<明細>`) では列になりません
- **長い文字の項目** (ファイルの項目に `"LongText": true`。「長いテキスト」などのカスタム項目): 読む・書く・部分一致・空かどうか・並べ替えはできます。
  等しい・等しくない・候補のどれか、の条件も使えます (大文字と小文字を区別します)。大きい / 小さいの条件・集計の軸や値・ほかのモジュールとの結び付き (LinkField を結ぶ列・LinkField の相手の列・一覧の結び付きの列) には使えず、エラーになります
- **書いても値が変わらない項目**: NetSuite のスクリプトやワークフローが保存のときに値を決める項目・表示専用の項目は、保存が成功しても値が変わらないことがあります (NetSuite は成功と返し、コネクターは検出しません)。
  画面ではフィールドを読み取り専用にしてください
- フォームやレコードの種別によっては、メタ情報にある項目でも NetSuite が「このレコードに無い項目」として保存を断ることがあります

0.1.1 までに作ったメタ情報のファイルには印がありません (そのままでも動きます。SuiteQL に列が無い項目を置くと、一覧を開いたときに無い列を名指しするエラーになります)。更新すると印が付き、その項目は REST で読むようになります。

### 明細 (サブリスト)

受注の明細 (`item`) のような明細は、親のレコードの列 (明細名の小文字・文字列) として見えます。
親のモジュールに一覧 (ListField) を置き、一覧の `DbColumn` にその列名を書きます (行を親の列に持つ一覧)。行のモジュールは DB の列に JSON 配列で持つ一覧と同じ作りです。

| 設定 | 書く値 |
|---|---|
| 親の一覧 (ListField) の `DbColumn` | 明細の列名 (`item`) |
| 一覧の `SearchCondition` | 行のモジュール。`LimitCount` は付けない |
| 行のモジュール | DataSource・DbTable・Id フィールドなし。ルートに JsonField を 1 つ置き、行の項目をノードにする |
| ノードのキー・行のフィールドの `DbColumn` | NetSuite の行の項目名そのまま (大文字・小文字も。`quantity`・`expectedShipDate`) |

- 参照の項目 (品目など) は、キーに相手の internal ID の文字列、`<キー>_refName` に表示名が入ります (`item` と `item_refName`)。表示名は読むだけで、保存では送りません
- 行で参照の項目を選ばせるときは、SelectField の候補を相手のモジュールから出します (`SearchCondition` に相手のモジュール、`ValueVariable` に `Id.Value`、`DisplayTextVariable` に表示する項目)。
  例は Example の `SalesOrderItem` (受注の明細の行。品目を品目のモジュールの候補から選ぶ) です
- 行の番号 `line` と、読んだときにあった行の番号の並び `_readLines` は結び付けなくてかまいません。読んだ行に入っていて、保存のときに行の突き合わせに使われます
- 日付は Date のノード + DateField、日時は DateTime のノード + DateTimeField (`SaveAsUtc` をオンにする) にしてください
- 新規では行をレコードの作成と一緒に送ります。更新では、変えた行・足した行・消した行だけを送ります (どの行も変わらなければ明細は送りません)
- 行の読み取り専用の項目 (金額など、メタデータで読み取り専用と書かれている項目) は、足した行でも今ある行でも送りません (エラーにもしません)。
  明細は行ごと全部の値が送られてくるので、値が違っても利用者が変えたのか、読んだ後に NetSuite の再計算やほかの人の保存で変わったのかを見分けられないためです
- 行の中のサブレコード (在庫の詳細など) は扱えません

ほかの人と同時に明細を変えたとき:

| 画面で読んだ後に NetSuite で起きたこと | 保存すると |
|---|---|
| 行が足された | 足された行は残ります (行を消す保存でも消しません) |
| 同じ行の項目が変えられた | 後から保存したほうの値になります (後勝ち) |
| 行が消された | その行を変えていた・残していた保存は、何も送らずにエラーになります。読み込み直してください |

- 同じ行 (同じ `line`) が 2 つある保存は、入力のエラーになります
- 読んだときに明細が空だった・行を全部消して保存したときは、読んだ後に足された行かどうかを見分けられないので、保存した内容が明細の全部になります

制限:

- **一覧の列に明細を出すと、行ごとに NetSuite へレコードの読み出しが 1 回ずつ出ます。** 明細は詳細の画面で見せ、一覧のレイアウトには置かないでください
- 親の明細の列 (`item`) を検索・並べ替え・集計には使えません (明細の列を検索条件に使うとエラー)。明細の中の項目で探す・集計するときは、下の「明細の表」を使います
- **明細の列 (ListField) のあるモジュールに AutoSubmitField (自動保存) を置かないでください。** 自動保存はレコードを読み直さないので、足した行は NetSuite が付けた行の番号 (`line`) を持たないまま画面に残ります。
  次の自動保存で明細の行が全部また送られ、その行は番号の無い新しい行としてもう一度足されます (保存のたびに同じ行が増えます)。
  番号の無い行は「前の保存で足した行をもう一度送ったもの」か「同じ内容の行をもう 1 つ足したもの」かを見分けられないので、コネクターでは防げません

### 取引のレコード

受注 (`salesorder`)・請求書 (`invoice`) などの取引も、ほかのレコードと同じに `DbTable` へ REST のレコード名 (小文字) を書きます。
一覧・検索・集計で SuiteQL の取引の表 (`transaction`) を読むための読み替えは、コネクターがします。
読み替えるのは次の取引です: salesorder・invoice・purchaseorder・estimate・journalentry・creditmemo・vendorbill・cashsale・customerpayment・vendorpayment・
itemfulfillment・itemreceipt・returnauthorization・vendorcredit・customerdeposit・opportunity・transferorder・workorder・workorderissue・workordercompletion・
workorderclose・assemblybuild・assemblyunbuild・inventoryadjustment・inventorytransfer・inventorycount・bintransfer・binworksheet・expensereport・customerrefund・
depositapplication・deposit・check・creditcardcharge・vendorreturnauthorization・purchaserequisition・blanketpurchaseorder・purchasecontract・requestforquote・
vendorprepayment・vendorprepaymentapplication。
この一覧に無い取引は、メタ情報の更新で取り込まれません (一覧・検索で読む表が分からないため)。

### 明細の表 (読み取り専用)

取引の明細の行を、表 1 つとして一覧・検索・並べ替え・集計できます (品目ごとの数量の合計、ある品目を含む受注の明細など)。
表の名前は `<取引のレコード名>_<明細の列名>` です (受注の `item` なら `salesorder_item`)。
メタ情報の更新で、次の取引の品目の明細 (`item`) について自動でメタ情報のファイルに入ります:
salesorder・invoice・estimate・creditmemo・cashsale・returnauthorization・opportunity・itemfulfillment・itemreceipt・transferorder。
SuiteQL の取引の明細の表 (`transactionline`) を読みます。
ほかの明細 (経費の明細など) と、品目と経費の両方の明細を持つ取引 (発注・仕入請求など)・仕訳には表ができません。
明細の表は取引の明細の行を明細の種類で分けずに読むので、明細の種類を 1 つに決められる取引だけにしています。

| 列 | 内容 |
|---|---|
| `uniquekey` | 行のキー (文字列)。モジュールの Id フィールドの `DbColumn` にします |
| `transaction` | 親の取引の internal ID (参照)。親のモジュールへの LinkField にすれば、親の項目 (メモ・日付など) で検索できます |
| `linesequencenumber` | 取引の中での行の順 (整数) |
| 行の項目 | 明細の行の項目 (`item`・`quantity`・`rate`・`amount`・`expectedshipdate` など。小文字。行の番号 `line` は除く) |

- 読むだけです。モジュールは CanCreate・CanUpdate・CanDelete をオフにします。書き込むとエラーになります。明細を変えるときは、親の取引の明細の列 (上の「明細 (サブリスト)」) で保存してください
- 明細の表は上の取引だけです (取引でないレコードの明細には表ができません)
- 一覧で並べる項目が同じ値の行は、`uniquekey` の順に並べます (ページングで行が抜けたり重なったりしないように)

### SuiteQL だけで読む表 (読み取り専用)

NetSuite には、REST のレコードが無く SuiteQL でしか読めない表があります。こうした表はメタ情報の更新では取り込まれません (取り込むのは REST のレコードの一覧にあるものだけです)。
読みたい表は、メタ情報のファイルと同じフォルダ (デザインのプロジェクトの `ServerFiles`) に `netsuite.<データソース名>.tables.json` を置いて、表と列を書きます。メタ情報の更新はこのファイルを変えません。デザインと一緒に配られます。

```json
{
  "Tables": [
    {
      "Name": "sampletable",
      "Key": "key",
      "Fields": [
        { "Name": "key" },
        { "Name": "parent", "Kind": "Reference" },
        { "Name": "name" },
        { "Name": "amount", "Kind": "Number" },
        { "Name": "startdate", "Kind": "Date" }
      ]
    }
  ]
}
```

| 項目 | 内容 |
|---|---|
| `Name` | SuiteQL の表の名前 |
| `Key` | 行を 1 つに決める列。省くと `id`。モジュールの Id フィールドの `DbColumn` にします。`Fields` に書いてある列でなければなりません |
| `Fields` の `Name` | SuiteQL の列の名前 |
| `Fields` の `Kind` | `String` (省いたとき)・`Boolean`・`Integer`・`Number`・`Date`・`DateTime`・`Reference` (ほかの表の行を指す値。文字として扱います) |
| `Fields` の `Required` / `LongText` | 必ず値がある列 / 長い文字の列 (上の「使えない項目・制限のある項目」と同じ制限) のとき `true` |

- 読むだけです。モジュールは CanCreate・CanUpdate・CanDelete をオフにします。書き込むとエラーになります
- 一覧・検索・並べ替え・集計・LinkField での結び付けは、ほかの表と同じに使えます
- LinkField で結ぶ 2 つの列は、種類を文字どうしにそろえてください (指される側の `Key` の列は `String`、指す側の列は `Reference`)。
  片方を数 (`Integer`) にすると、結び付けが文字への変換つきになり、表によっては NetSuite が断ります
- 列と種類は自分で調べて書きます (NetSuite のレコードカタログ、または SuiteQL で数行読んでみる)。SuiteQL の結果は値の無い列を省くので、1 行だけ読んでも全部の列は分かりません
- 列の名前が誤っていると、一覧を開いたときに無い列を名指しするエラーになります。ファイルの書き誤り (JSON の誤り・`Key` の列が `Fields` に無いなど) は、ファイルの名前と誤りの場所を入れたエラーになります
- メタ情報のファイルに同じ名前のレコードがあれば、そちらが使われます。取引のレコードの名前 (`salesorder` など) は書けません

### 取引の添付ファイル

受注などの取引に付いたファイルを、詳細の画面で一覧・ダウンロード・追加・外すことができます。
フィールドは「NetSuite の添付ファイル」(`NetSuiteAttachmentsFieldDesign`) で、`DbColumn` に `files` を選びます。
`files` はメタ情報の更新で取り込んだ取引 (上の「取引のレコード」の一覧のもの) に必ずある列で、NetSuite の項目ではありません (メタ情報のファイルにも書かれません)。
取引でないレコード・明細の表にはありません。

| 操作 | NetSuite で行うこと |
|---|---|
| 一覧 | 接続文字列の保存検索を最後のページまで実行し、表示している取引のファイルだけを取り出す。一覧の 1 ページで 1 回 (行ごとには実行しない)。結果は持っておかない |
| 足す | レコードを保存した後、ファイルを 1 つずつ File Cabinet のフォルダ (`AttachmentFolderId`) に登録し、取引に添付する |
| 外す | 保存の直前に保存検索で読んだ「その取引のファイル」に ID が一致するものだけを、取引から外す。File Cabinet のファイルは消さない |
| ダウンロード | 利用者がその取引を読めて、フィールドの読み取りの権限があり、保存検索でその取引にそのファイルが付いているときだけ中身を返す |

- 取引を削除しても、ファイルは File Cabinet に残ります (コネクターはファイルに何もしません)
- 保存検索が無いときは、ファイルを足すことだけができます (一覧は空・外す指定は無視・ダウンロードはできません)
- 足したファイルは、保存した後もレコードを読み直すまで名前だけが出ます (ダウンロード・外すは読み直してから)
- 1 ファイル 10 MB まで (NetSuite の上限。フィールドの「1 ファイルの上限 (MB)」の既定も 10)。空のファイル・一度に 100 個を超えるファイルは選べません
- 条件・並べ替え・集計には使えません (使うとエラー)。レコードのコピーでは写しません

#### NetSuite 側の準備

1. ファイルを置くフォルダを File Cabinet に作り、internal ID を `AttachmentFolderId` に書く
2. 保存検索を作る (Lists › Search › Saved Searches › New › Transaction)
   - 条件: ファイルの付いている行だけにする (例: File の Internal ID が空でない)。明細ごとに同じ組が出ないよう Main Line = True にする (重なってもコネクターが 1 つにまとめます)
   - 結果の列: Internal ID (取引)・File の Internal ID・File の Name。必要なら File の Size と Type
   - ID (`customsearch_...`) を付けて保存し、連携用のロールが実行できるようにする (公開するか、ロールに使わせる)
   - 保存検索の条件・並びは REST から変えられないので、保存検索で絞った範囲がそのまま一覧の対象になります。全部の取引を最後のページまで読むので、対象を絞り込んでおくと速くなります
3. REST で実行したときの結果の列の名前を確かめて、接続文字列の `AttachmentSearch...Column` に書く (結合した列 = File の列の名前は、実物の結果で確かめてください)
4. 連携用のロールに、File Cabinet (Documents and Files) の作成・参照、取引の編集 (添付・外す)、保存検索の実行の権限を付ける。トークンの scope は `rest_webservices` のままで、ほかの scope は要りません (実物では未確認)

```json
"ConnectionString": "Provider=NetSuite;...;AttachmentFolderId=100;AttachmentSavedSearchId=customsearch_transaction_files;AttachmentSearchFileColumn=file_internalid;AttachmentSearchFileNameColumn=file_name;AttachmentSearchFileSizeColumn=file_documentsize"
```

#### アプリへの組み込み (3 か所)

画面 (Client) のプロジェクトに `Codeer.LowCode.Blazor.Connectors.NetSuite` を追加し、

1. 起動時に `NetSuiteFieldsInitializer.Initialize()` を呼ぶ (クライアントとサーバーの両方。デザインを読む前。デザイナは `NetSuiteDesignerInitializer.Initialize` が呼ぶ)
2. コントローラーからコネクターを渡した `DbAccessor` を使えるようにする (例: `DataService` のプロパティ)
3. ダウンロードの口を `NetSuiteAttachmentsFieldDesign.DownloadUrl` (`api/netsuite/attachments/download`) に置く。クエリは `module`・`id`・`field`・`fileId`

```csharp
[Authorize]
[HttpGet(NetSuiteAttachmentsFieldDesign.DownloadUrl)]
public async Task<IActionResult> DownloadAsync(string? module, string? id, string? field, string? fileId)
{
    //読めるかの判定 (レコード・フィールドの権限・その取引のファイルか) は GetAttachmentAsync が持つ。読めなければ null
    var file = await NetSuiteAttachments.GetAttachmentAsync(_dataService.DbAccess, _dataService.ModuleDataIO, _dataService.Design.DesignData, module, id, field, fileId);
    if (file == null) return NotFound();
    Response.Headers.XContentTypeOptions = "nosniff";
    return File(file.Content, "application/octet-stream", file.FileName);
}
```

見本は Example の `NetSuiteAttachmentsController.cs` (ファイル名の制御文字を外す・監査ログ) にあります。

#### 保存が途中で失敗したとき

レコードの保存とファイルの登録・添付は NetSuite でそれぞれ確定します。途中で失敗すると、レコードは保存済みのまま `NetSuiteException` になり、
`RecordId` に取引の internal ID、`UnattachedFileIds` に File Cabinet に登録したが添付できなかった (または添付できたか分からない) ファイルの ID が入ります。
メッセージには、どこまで済んだか (添付できたファイル・送っていないファイルの数) が入ります。

コネクターは書き込みをやり直さず、登録したファイルも消しません。同じ保存をそのままやり直すと、済んだ分のファイルが二重に付きます。
利用者には、レコードを開き直して付いているファイルを確かめ、足りないファイルだけを足し直してもらってください (Example の文言はそうしています)。
添付できなかったファイルは File Cabinet に残るので、要らなければ NetSuite で消してください。

## NetSuite のアカウントでログインする

NetSuite は OpenID Connect のプロバイダになれます。コネクターの `NetSuiteLoginProvider` (`.Server`) をアプリの外部ログインの対応表に足すと、
ログイン画面に「NetSuite」のボタンが出て、NetSuite のアカウントでアプリにログインできます (Extras の Entra ID / Google と同じ外部ログインの口 `IExternalLoginProvider` の NetSuite 版)。

**本人は従業員の internal ID で決めます。メールは突き合わせに使いません。**
NetSuite の ID トークンの `sub` は「ロールの ID;従業員の internal ID」で、`email_verified` は `false` で返ります (確かめられたメールとして扱えない)。
そこで `sub` の従業員の internal ID をユーザー名 (アプリのユーザーと突き合わせる値) にします。同じ人が別のロールでログインしても同じユーザーになります。

ログインした人をアプリのどのユーザーにするかで、2 つの方式があります。

| | 方式 1: ユーザーの表は DB | 方式 2: NetSuite の従業員をユーザーにする |
|---|---|---|
| ユーザーモジュール | DB の表 (`AppUser` など) | NetSuite の `employee` のモジュール |
| 突き合わせ | 従業員の internal ID と、ユーザーの表の外部ログイン名の列 | 従業員の internal ID と、従業員の Id |
| ユーザーの登録 | アプリの側で行を作る (行の無い人はログインできない) | 要らない (NetSuite の従業員がそのままユーザー) |
| パスワードのログイン | 併用できる | できない (パスワードの列を持たない) |
| セッションの失効 (DbColumnSessionStamp) | 使える | 使えない |

### NetSuite 側の準備

- **機能を有効にする**: OAuth 2.0
- **インテグレーションレコード**: Authorization Code Grant を有効にし、Scope に `openid` と `email` を選ぶ。Redirect URI に `https://<アプリのホスト>/signin-netsuite` を書く。Client ID と Client Secret を控える
- **ロールの権限**: ログインする人のロールに Log in using OAuth 2.0 Access Tokens
- ID トークンに名前のクレームは無いので、アプリに出す名前はユーザーモジュールの表示名から取ります
- ログアウトはアプリのログアウトだけです (アプリのログイン画面に戻り、NetSuite のログインは残ります)。NetSuite の end_session はアプリの戻り先に戻さず NetSuite のログアウトのページで終わるため、NetSuite のログアウトはしません

### アプリの設定

ホストの外部ログインの対応表 (`Source/Example` では `Extras/ExternalLoginTable.cs`) に 1 行足し、設定は `appsettings.json` の `NetSuiteLogin` に書きます。
Client Secret は `appsettings.Development.json` か環境変数に置き、リポジトリに入れないでください。

```csharp
if (config.NetSuiteLogin.IsConfigured) list.Add(new NetSuiteLoginProvider(config.NetSuiteLogin));
```

```json
{
  "NetSuiteLogin": {
    "ClientId": "<インテグレーションレコードの Client ID>",
    "ClientSecret": "<インテグレーションレコードの Client Secret>",
    "ServiceUrl": "https://<アカウント ID>.suitetalk.api.netsuite.com"
  }
}
```

| キー | 書く値 |
|---|---|
| `ClientId` / `ClientSecret` | インテグレーションレコードの値。`ClientId` が空ならログインのボタンは出ない |
| `ServiceUrl` | アカウント固有の SuiteTalk の URL (データソースの `ServiceUrl` と同じ)。`<ServiceUrl>/.well-known/openid-configuration` を読む |
| `DisplayName` | (任意) ボタンに出す名前。空なら `NetSuite` |
| `UseUserAccess` | (任意) `true` で、NetSuite のアカウントでログインした人の読み書きをその人の NetSuite のロールの権限で行う (下の「ログインした人の権限で読み書きする」)。既定は `false` |

`ServiceUrl` は https でないと動きません (ASP.NET Core の OpenID Connect が https でしか設定を読まないため)。手元のモックで試すときも https で起動します ([NetSuiteMock.md](NetSuiteMock.md))。

### 方式 1: ユーザーの表は DB

ユーザーモジュール (`AppUser` など) に従業員の internal ID を入れるフィールド (TextField など) を足し、ログインアカウントの契約 (`LoginAccount`) の `ExternalLoginName` にそのフィールドを選びます。
NetSuite でログインした人の従業員の internal ID が、どれかの行のそのフィールドと一致すればその行のユーザーになります。一致する行が無ければ、ログイン画面に「このアカウントは登録されていません」で戻ります。
パスワードのログイン (`LoginName` / `PasswordHash`) はそのまま使えます。パスワードを持たない行 (NetSuite でだけログインする人) も作れます。

### 方式 2: NetSuite の従業員をユーザーにする

デザインのユーザーモジュール (`CurrentUserModuleDesignName`) を、NetSuite の `employee` のモジュールにします。

| フィールド | DbColumn | |
|---|---|---|
| Id (IdField) | `id` | 従業員の internal ID がユーザーの Id になる |
| 表示名 (TextField) | `entityid` | 画面に出す名前 |
| メール (TextField) | `email` | NetSuite のログインのメール |
| LoginAccount (ログインアカウントの契約) | | `LoginName` = メール、`ExternalLoginName` = Id、`DisplayName` = 表示名。パスワード・有効フラグ・セッションの印は選ばない |

- モジュールは読むだけにします (CanCreate / CanUpdate / CanDelete をオフ)。従業員の登録・無効化は NetSuite でします
- NetSuite のデータソースのロールに従業員を読む権限が要ります (ログインする人のロールではありません)。権限が無いと、メタ情報に `employee` が入りません
- パスワードのログインはできません。管理者もパスワードでは入れないので、最初から NetSuite でログインできる人をそろえておきます
- セッションの失効 (DbColumnSessionStamp) は使えません (ログインの仕組みは、NetSuite のようなコネクターのデータソースではユーザーの行を読むことだけに対応していて、セッションの印には対応していません。契約で選ぶとエラーになります)

**ホストの結線**: ログインの仕組み (Extras の `LoginAccountStore`) は、ユーザーの行をモジュールの読み書きを通さずに、ホストから渡された `IDbAccessor` で読みます。
方式 2 では、そこに NetSuite のコネクターを渡した `DbAccessor` (`ModuleDataIO` に渡すのと同じもの) を渡してください。コネクターを渡していない `DbAccessor` を渡すと、NetSuite のデータソースを DB として開こうとしてログインが失敗します。
`Source/Example` では `DataService` にコネクターを渡した `DbAccess` を 1 つだけ持たせ、`ModuleDataIO`・ログイン (パスワード・外部ログイン・Cookie の照合)・Extras の機能・一時ファイルの管理に渡しています。

ログインに使う従業員と、データソースの M2M の設定 (インテグレーションの Entity とロール) は別のものです。
既定では、NetSuite への読み書きは、ログインした従業員ではなく、データソースの M2M の Entity とロールの権限で行われます。

### ログインした人の権限で読み書きする

`NetSuiteLogin` の `UseUserAccess` を `true` にすると、NetSuite のアカウントでログインした人の要求は、その人がログインのときに選んだ NetSuite のロールの権限で読み書きします。
NetSuite が見せないレコードは一覧に出ず、権限の無い保存は NetSuite が断り、NetSuite の更新者・システムノートにもその人が残ります。モジュールの権限設定はこれまでどおり効きます (両方を通ったものだけが読み書きできます)。

**NetSuite 側の準備** (ログインの準備に足すもの):

- インテグレーションレコードの Scope に **REST Web Services** を足す (`openid`・`email` と合わせて 3 つ)
- ログインする人のロールに **REST Web Services** と、アプリで扱うレコードの権限 (一覧・検索には SuiteAnalytics Workbook も) を付ける。データソースの連携用のロールに付けたものと同じ種類の権限が、ログインする人のロールにも要ります
- ログインする人それぞれに NetSuite のユーザー (ライセンス) が要ります

**ホストの結線**: `NetSuiteUserAccess` (`.Server`) をアプリで 1 つ作り、コネクターに渡す接続を `Apply` に通します (`Source/Example` では `Infrastructure/DataService.cs`)。

```csharp
static readonly NetSuiteUserAccess _netSuiteUserAccess = new(SystemConfig.Instance.NetSuiteLogin);
...
Connectors = NetSuiteConnection.FromDataSources(SystemConfig.Instance.DataSources)
    .Select(e => new NetSuiteConnector(_netSuiteUserAccess.Apply(e, httpContextAccessor), metadataFile)).ToArray(),
```

**動き**:

- ログインのときに NetSuite が返したアクセストークンとリフレッシュトークンは、アプリのログインの Cookie (暗号化されている) に入ります。アクセストークン (60 分) が切れたら、リフレッシュトークンで取り直します (取り直したトークンはサーバーのメモリに持ちます)
- リフレッシュトークンの期限 (7 日) が切れた・NetSuite で取り消されたときは、NetSuite を読む操作が認証のエラーになります。ログアウトしてログインし直すと戻ります。「ログイン状態を保持する」でアプリの Cookie が残っていても、7 日を過ぎたらログインし直しが要ります
- NetSuite のアカウントでログインしているのに Cookie にトークンが無い要求 (この設定を入れる前のログイン・ネイティブアプリからのログイン) は、連携用のロールで読み書きせず、ログインし直しを求めるエラー (`Authentication`) になります。設定を入れたら、利用者にログインし直してもらってください
- 次の要求は、今までどおりデータソースの接続 (連携用のロール) で読み書きします: パスワードなどほかの方法でログインした人・ログインの処理そのもの (ユーザーの行の読み出し・Cookie の照合)・ジョブなどアプリが決めた処理・デザイナ (メタ情報の更新)。
- AI チャットのエージェントのように、要求の外で動くが利用者の依頼で自由にレコードを読む処理は、連携用のロールで読ませないでください。認証の後のミドルウェアで要求のたびに `NetSuiteUserAccess.RememberAsync(context)` を呼んでその利用者のトークンを控え、その処理の接続を `ApplyRemembered(connection, userId)` で作ると、依頼した人のトークンで読みます (Example の `Program.cs` / `DataService` / `AIChatAgentTable`)。控えはログアウトでは消えず (ログアウト後も動いている処理が連携用のロールで読み続けないように)、その利用者がほかの方法でログインした要求が来ると消えます。
  全員をその人の権限にしたいときは、パスワードのログインを使わない構成 (ユーザーモジュールを NetSuite の従業員にする方式 2 など) にします
- ログインの設定とデータソースの `ServiceUrl` が同じアカウントのときだけ働きます (別のアカウントのデータソースには、ログインした人のトークンを送りません)
- 表と項目の定義 (メタ情報) は連携用のロールで読んだものです。ログインした人のロールで見えない項目を画面に置いていると、その画面の読み出しを NetSuite が断ることがあります。連携用のロールで見える範囲を、ログインする人のロールにも見せておきます
- 設定を `true` に変えた後は、ログイン済みの人もログインし直すまでは連携用のロールのままです (Cookie にトークンが無いため)

## 動き

### 一覧・検索

モジュールの検索条件・並び・ページングは SuiteQL になって NetSuite で実行されます。
ほかの NetSuite のモジュールへのリンク越しの項目 (LinkField の表示名など) は結合になります。

- ページをまたいでも順序が変わらないよう、並びの最後に internal ID が足されます。
- 件数を絞らない読み出しは 1000 行ずつ読み進め、`MaxRows` を超えたらエラーにします。一覧には表示件数を設定してください。
- 日付は日付のまま、日時は UTC として読み書きします。
- 集計 (件数・合計・平均・最小・最大、項目や日付の区切りごと) も SuiteQL になって NetSuite で実行されます。

### 保存

| 操作 | NetSuite への要求 |
|---|---|
| 新規 | レコードの作成。NetSuite が採番した internal ID が Id になる |
| 更新 | 変更したフィールドの項目だけを更新する。空にしたフィールドは項目を消す |
| 削除 | レコードの削除 |

- 項目名や値を NetSuite が受け付けなければ、保存は NetSuite のメッセージのエラーになります。
- **NetSuite への保存はレコード 1 件ごとに確定します。** 同じ保存の中のほかの処理が失敗しても戻りません。
  1 回の保存で NetSuite のレコードを複数書く画面や、NetSuite と DB を一緒に書く画面は、途中まで保存された状態が起こりえます
  (保存がデータソースごとに確定するのは、DB のデータソースを 2 つ使うときと同じです)。そろっていないと困る組み合わせは、画面を分けてください。
- 複数のレコードの追加も 1 件ずつ作ります。保存が途中で失敗したときは、NetSuite に書き込み済みのレコード (モジュール・Id・追加 / 更新 / 削除) が保存の結果に載ります
  (書き込み済みのレコードは残ります。`ModuleSubmitResult.UnrevertedRecords`。画面には送りません)。利用者向けの文言はホストが作ります。
  `Source/Example` の `ExceptionHandlerUtils` は、エラーのメッセージに「次のレコードは NetSuite に書き込み済みです (取り消されません): Customer 501 (追加)」のように書き添えます。照合してから続きを保存してください
- 読み取り専用の項目は、新規では送らず、更新で変えると NetSuite に送る前にエラーにします。明細の行の読み取り専用の項目は、新規でも更新でも送りません (エラーにしません)。
- **書き込みの条件は、先に読んで条件に合うかを確かめてから、Id を指定して書きます。** データの書き込み条件 (DataWriteCondition) は保存の前にレコードを読んで確かめ、
  論理削除のモジュールの更新は「削除済みでない」ことを読んで確かめます。削除は Id だけで行います。
  確かめてから書くまでの間に NetSuite でデータが変わると、条件に合わなくなったレコードにも書きます (保存の時点で条件に合うことは保証しません)。
  「承認の前だけ編集できる」のように保存の時点で条件に合うことが必要な画面は、NetSuite 側 (ワークフロー・スクリプト・ロールの権限) で書き込みを止めるか、編集できないようにしてください。
  Id だけを指定する普通の更新・削除は先に読みません
- 書き込みを送ったあと応答を受け取れなかった場合と、NetSuite がサーバー側の失敗 (503 以外の 5xx) を返した場合は、実行されたかどうかが分かりません。
  コネクターはやり直さず (二重に作らないため)、`WriteResultUnknown` のエラーにします。NetSuite 側で結果を確かめてください。
  書き込みへの 503 は `ServiceUnavailable` のエラーにします (これもやり直しません)。NetSuite が処理を始めていないと言い切れる資料は無いので、
  利用者にはやり直す前に NetSuite で保存されていないことを確かめてもらってください (Example の文言はそうしています)。
  作成・更新・ファイルの登録・添付の付け外しが NetSuite につながる前に失敗したとき (名前を解決できない・接続を拒まれた・TLS でつながらない・プロキシを通れない) は、何も送られていないので `ServiceUnavailable` のエラーです (下の「エラー」)。削除だけは、送った後に切られると .NET が自動で送り直すため、つながらなかったのがその送り直しかどうかを見分けられません。つながる前の失敗でも `WriteResultUnknown` にします

## エラー

コネクターの失敗は `NetSuiteException` で、`Kind` で種類が分かります。

| Kind | 内容 |
|---|---|
| `NotSupported` | 設定の誤り・コネクターが扱えない操作 |
| `Authentication` | 認証の失敗 (鍵・証明書・Client ID・M2M の設定) |
| `PermissionDenied` | NetSuite 側のロールの権限不足 |
| `InvalidRequest` | 入力・業務ルールのエラー。`ErrorCode` / `ErrorPath` に NetSuite のコードと項目。読み出し・トークンを取る要求にリダイレクト (3xx) が返ったときもこれです (従わないので要求は処理されていない。`ServiceUrl` がアカウントの SuiteTalk の URL かを確かめる。書き込みへのリダイレクトは `WriteResultUnknown`) |
| `NotFound` | 対象が無い |
| `Conflict` | 読んだ後に NetSuite でデータが変わっていた (明細の行が消されていた)。何も送っていない。読み込み直してやり直す |
| `RateLimited` | 同時実行・呼び出し量の制限 (やり直しても解消しなかった) |
| `ServiceUnavailable` | NetSuite 側・通信の障害。メッセージに接続先のホスト名は入りません (原因は `InnerException` に入ります) |
| `ServiceUnavailable` (TLS でつながらない) | サーバーの証明書を信頼できない・途中の機器 (プロキシなど) が通信を差し替えている・TLS のバージョンが合わない。読み出しでもやり直さず、何も送らずに 1 回で失敗します。メッセージは `Could not establish a TLS connection to NetSuite, so nothing was sent.` で始まり、原因は `InnerException` に入ります。トークンを取る段階で起きたときも同じです。ただし削除は `WriteResultUnknown` です (上の「保存」) |
| `ServiceUnavailable` (つながらず何も送られなかった) | NetSuite につながらなかった (名前を解決できない・接続を拒まれた・プロキシを通れない)。要求はまだ送られていないので、書き込み (作成・更新・ファイルの登録・添付の付け外し) でも `WriteResultUnknown` にはしません (削除だけは `WriteResultUnknown`。上の「保存」)。メッセージは `Could not connect to NetSuite, so nothing was sent.` (トークンを取る段階なら `Could not reach the NetSuite token endpoint (network error or timeout), so nothing was sent.`) で、原因は `InnerException` に入ります |
| `WriteResultUnknown` | 書き込みを送ったが、実行されたかどうかが分からない (応答を受け取れなかった・503 以外のサーバー側の失敗が返った・リダイレクト (3xx) が返った。リダイレクトには従いませんが、返した側が処理していないとは言い切れません。`ServiceUrl` も確かめる) |

読み出しは一時的な失敗 (制限超過・障害・通信の失敗) を時間を置いて 3 回までやり直します (TLS でつながらないときを除く)。書き込みは、実行されていないことが確かな失敗だけをやり直します。
レコードは保存したがファイルの添付が途中で失敗したときは、`RecordId` と `UnattachedFileIds` が入ります (上の「取引の添付ファイル」)。

例外のメッセージは英語で、項目名やレコードの種別を含みます。本番の画面には出さず、`Kind` を見て利用者向けの文言にしてください (例は Example の `ExceptionHandlerUtils`)。

## 扱えないもの

- サブレコード (住所など)・複数選択の項目・明細の行の中のサブレコード
- 取引でないレコードの明細の中の項目での検索・並べ替え・集計、明細の表の無い取引・明細の中の項目での検索・並べ替え・集計 (表のある取引の品目の明細は「明細の表」で読めます)
- 上の一覧に無い取引のレコード
- 固定の選択肢の表示名の取り込み (値だけが入ります。表示名は Enum に書きます)
- ExecuteSqlField・QueryField などの SQL を直接書く機能
- 複合キー、Id の手入力
- OptimisticLockingField による同時更新の検出 (NetSuite には条件つきの更新が無く、確実には検出できない)
- 外部 ID を鍵にした作成・更新 (Upsert)。モジュールの Id は常に internal ID
- 保存検索 (添付ファイルの一覧に使う以外)・Dataset・レコードのアクション・変換
- 取引でないレコードの添付ファイル、File Cabinet のファイルの削除・差し替え
- NetSuite の従業員をユーザーにしたとき (ログインの方式 2) のパスワードのログイン・セッションの失効
