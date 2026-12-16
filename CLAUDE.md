# Codeer.LowCode.Blazor.Connectors.NetSuite - Project Guide

引き継ぎの入口は `Docs/Handover.md` (いまの状態・準備・次にやること・守ること)。

## プロジェクト概要

製品名は Elaphos (旧称 Codeer.LowCode.Blazor。文中の CLB はその略)。パッケージ ID・名前空間・リポジトリ名は `Codeer.LowCode.Blazor` のまま。

Elaphos のモジュールを Oracle NetSuite のレコードに結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.NetSuite.Server` / `Codeer.LowCode.Blazor.Connectors.NetSuite.Designer` / `Codeer.LowCode.Blazor.Connectors.NetSuite` (画面の添付ファイルのフィールド) (MIT) として配布する。

- **ターゲット**: .NET 8.0 / C# (Nullable 有効, ImplicitUsings 有効)
- **本体リポジトリ**: `Codeer.LowCode.Blazor` (社内の非公開リポジトリ。参照用、ここからは編集しない)。本体は NuGet パッケージで参照する。本体がコネクターに渡すものの約束はマニュアルの [データソースのコネクターを作る](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md)
- **作りの手本**: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras
- **同じ作りのコネクター**: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Pleasanter ・ https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Kintone ・ https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.FileMaker ・ https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.M365
- **利用者向けドキュメント**: `Docs/NetSuite.md`
- **TODO**: `Docs/TODO.md` (これから対応する予定のもの。TODO はこのファイルに置いて Git で管理する)
- **調査資料**: `Docs/01_netsuite_api_inventory.md` (API 調査) / `Docs/02_netsuite_specification_draft.md` (仕様案) / `Docs/03_research_request.md` (追加調査の依頼) / `Docs/04_research_request_design.md` (作りの分岐を決めるための調査の依頼) / `Docs/05_design_research_results.md` (04 の調査の回答) / `Docs/06_sandbox_verification_plan.md` (Sandbox で確かめることの計画) / `Docs/07_connector_review.md` (2026-11-16 の外部レビュー。6 件の指摘。対応状況は末尾) / `Docs/07_netsuite_connector_addendum.md` (添付ファイルの調査。実物で確かめる F01〜F07 は §7)

## リポジトリ構成

```
Source/
├── Codeer.LowCode.Blazor.Connectors.NetSuite.slnx
├── Codeer.LowCode.Blazor.Connectors.NetSuite.Server/ # サーバー側ライブラリ (WPF・ASP.NET に依存しない)
│   ├── NetSuiteConnector.cs           # 本体の IDataSourceConnector の実装 (公開の入口。ホストが DbAccessor の Connectors に渡す)。読み出し・件数・集計 = SuiteQL、作成・更新・削除 = REST
│   ├── NetSuiteConnection.cs          # 接続 1 つ: 認証・送信 (再試行・エラー分類)・定義の取得 (メタ情報の更新のときだけ)・SuiteQL・レコード操作
│   ├── NetSuiteMetadataFile.cs        # メタ情報のファイル (デザインのサーバー専用ファイル) の書き出しと読み込み。FromProject / FromDeployedDesign / UpdateAsync
│   ├── NetSuiteMetadataProgress.cs    # メタ情報の更新の進み具合 (UpdateAsync の知らせ先に渡す)
│   ├── NetSuiteConnectionSettings.cs  # ConnectionString "Provider=NetSuite;..." の読み取り
│   ├── NetSuiteRecordDefinition.cs    # REST メタデータ (JSON Schema) → 列の定義
│   ├── SuiteQlBuilder.cs              # 本体の問い合わせの部品 (ConnectorSelectQuery / ConnectorRowSource / ConnectorAggregateQuery) → SuiteQL の文
│   ├── SuiteQl.cs                     # SuiteQL の値の書き方・取引の種別・符号が逆の列・主の行の列などの対応表
│   ├── NetSuiteSublistJson.cs         # 明細の列の値 (行の JSON 配列) と REST の明細の本文の変換・更新の差分
│   ├── NetSuiteAttachments.cs         # 添付の列 (files) の値の解釈 (足す base64 / 外す deleted)・読んだファイルの JSON・ダウンロードの入口 (GetAttachmentAsync)
│   ├── NetSuiteAttachmentFile.cs      # ダウンロードの結果 (GetAttachmentAsync が返す)
│   ├── NetSuiteUserAccess.cs          # ログインした人のトークンで読み書きする (NetSuiteLogin の UseUserAccess。Cookie のトークン + リフレッシュ。接続は NetSuiteConnection.ForUser)。ログインしていない経路は M2M のまま
│   ├── NetSuiteLoginProvider.cs       # アプリのログインを NetSuite のアカウントで (Extras の外部ログインの口 IExternalLoginProvider の NetSuite 版)。本人 = sub の従業員の internal ID
│   └── NetSuiteException.cs
├── Codeer.LowCode.Blazor.Connectors.NetSuite/   # 画面用 (Razor クラスライブラリ・net8)。取引の添付ファイルのフィールド (Kintone の添付と同じ作り)
│   ├── NetSuiteAttachmentsFieldDesign.cs / NetSuiteAttachmentsFieldData.cs / NetSuiteAttachmentsField.cs / NetSuiteAttachmentsFieldComponent.razor
│   └── NetSuiteFieldsInitializer.cs   # Initialize() = アセンブリを読み込む (クライアント・サーバーの起動時。デザイナは .Designer の Initialize が呼ぶ)
├── Codeer.LowCode.Blazor.Connectors.NetSuite.Designer/   # デザイナ用 (WPF)。AI 用の仕様ドキュメントの登録・メタ情報の更新メニュー・デザイナ用のコネクター
│   ├── NetSuiteDesignerInitializer.cs # Initialize(env) = SpecDocs の登録 / Setup(env) = Tools のメニュー / CreateConnectors (開いているプロジェクトのメタ情報のファイルから読む)
│   ├── NetSuiteMetadataUpdateWindow.cs # メタ情報の更新の進み具合を出すモーダル (中止できる)
│   └── SpecDocs/NetSuite.md           # AI が NetSuite のモジュールを設計するための仕様 (デザイン側のことだけを書く)
├── NetSuite.Mock/   # NetSuite のモック (ASP.NET Core・SQLite のインメモリ)。利用者が手元で起動して試す用。パッケージにしない
│   ├── MockNetSuite.cs                # 定義・データ・トークンを持ち、REST の要求に応える
│   ├── MockNetSuiteEndpoints.cs       # /services/rest/... の結び付け (MapMockNetSuite。テストは TestServer で同じものを立てる)
│   ├── MockSuiteQl.cs                 # SuiteQL を SQLite で動かす (文の確認・ROWNUM は断る・日時に日数の数を足す式・連携用のユーザーの時刻帯・Oracle の関数。NUMTODSINTERVAL は実物と同じく 400)
│   ├── MockRecordType.cs              # mock-data.json の読み取りと値の変換
│   ├── MockFileCabinet.cs             # File Cabinet (登録・属性・中身)・!attach / !detach・保存検索 (取引に付いたファイル。ページ送り)
│   ├── MockOidc.cs                    # アプリのログイン用の OpenID Connect のプロバイダ (discovery・認可の画面・認可コード + PKCE・JWKS・PS256 の ID トークン)。相手は employee の行
│   └── mock-data.json                 # 既定の定義と初期データ (架空のサンプル)。利用者向けの説明は Docs/NetSuiteMock.md
├── Codeer.LowCode.Blazor.Connectors.NetSuite.Test/   # NUnit。HTTP は偽物 (Harness/FakeNetSuite) とモック (Harness/MockHarness = モック + 本物のコネクター + 本体の ModuleDataIO)
│                                    # MockLoginAccountTest = Extras の LoginAccountStore の SQL がコネクターを通るか
├── Example/                         # サンプル (パッケージにしない)。動かし方は Docs/Example.md
│   ├── LowCodeApp.Designer/         # コネクターを組み込んだデザイナ (WPF・net8)。結線の見本 (App.xaml.cs / DbAccessorFactory.cs) 兼 GUI テストの対象。Design の AppUser のため Extras.Designer も組み込む
│   ├── LowCodeApp.Server/ LowCodeApp.Client/ LowCodeApp.Client.Shared/   # Web アプリ (net10)。Starter の Cookie ホストを StarterTool export-app で書き出したもの (Starter ffe96d2 に合わせ済み)
│   │                                # テンプレートとの違い: DataService.cs の結線 (DbAccessor の Connectors に NetSuiteConnector。メタ情報は配られたデザインから)・.Server と無印の ProjectReference・
│   │                                # NetSuite のデータソースも読める DbAccess を渡す所 (AccountController・ExtrasController・CookieAuthentication・ExternalLoginUserResolver・Extras/AIChatAgentTable・Extras/ExtrasApiTable・Jobs/JobRuntimeHost のサービスアカウント)・
│   │                                # NetSuite のログイン (Extras/ExternalLoginTable・SystemConfig.NetSuiteLogin)・ExceptionHandlerUtils の NetSuite の文言と UnrevertedRecords の書き添え・
│   │                                # 添付ファイル (NetSuiteFieldsInitializer の呼び出し 2 か所・Controllers/NetSuiteAttachmentsController.cs・ExceptionHandlerUtils の添付の文言)・appsettings (Main = SQLite / NetSuite)・パッケージの版 (公開済みの版)
│   │                                # NetSuite の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__NetSuite)
│   ├── Design/                      # デザインのプロジェクト。Customer / Subsidiary / CustomRecordSample / Item / SalesOrder (+ 行 SalesOrderItem。添付ファイル Files は詳細と一覧) / SalesOrderLine (明細の表) / Employee (NetSuite)・AppUser (SQLite。NetSuite従業員ID の列 = 外部ログイン名)・ServerFiles/netsuite.NetSuite.metadata.json (モックから書き出したメタ情報。テストが一致を確かめる)
│   └── Data/main.sql                # ログインするユーザーの表と admin / admin・NetSuite でだけ入るユーザー (モックの従業員 1 のメール)
├── Codeer.LowCode.Blazor.Connectors.NetSuite.SeleniumTest/   # NUnit のブラウザテスト (ヘッドレス Chrome)。Example の Web アプリを別プロセスで起動して操作する
│   ├── Harness/MockServer.cs          # モックをこのプロセスの Kestrel で 127.0.0.1 の空きポートに立てる・モックのデータを SuiteQL で確かめる
│   ├── Harness/AppServer.cs           # 一時フォルダに鍵・SQLite・App.zip を作り、Example の Server を環境変数で設定を上書きして起動 (止めるのは自分が起動したプロセスだけ)
│   ├── PageObject/                    # 手書き (Example のデザイナには pageobject の CLI が無い)。モジュールのレイアウトを変えたら合わせる
│   └── Scenario/                      # 一覧 (リンク先の名前)・検索・作成/更新/削除・受注の明細の作成/変更/追加/削除と明細の表の検索 (SalesOrderTest)・受注の添付ファイル (SalesOrderAttachmentsTest)・NetSuite のアカウントでのログイン (NetSuiteLoginTest。モックを https で別に立てる)
└── Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest/   # NUnit の GUI テスト。Example のデザイナを起動して Friendly で操作する
    ├── Harness/MockServer.cs          # モックを Kestrel で 127.0.0.1 の空きポートに立てる (要求を数える・同じポートで立て直す)。DeadPort = 届かない NetSuite
    ├── Harness/DesignProject.cs       # テストごとの一時フォルダ: 空のデザインプロジェクト (NetSuite のデータソースだけ) とその場で作った鍵
    └── Drivers/DesignerDriver.cs      # 起動 (引数で app.clprj を開く)・メニュー・トースト・MessageWindow・テーブルの定義・モジュール作成・デザインチェック
```

パッケージは 3 つ (Extras と同じ分け方): サーバーは `.Server`、デザイナは `.Designer` (`.Server` と無印に依存)、画面 (Client) は無印 `Codeer.LowCode.Blazor.Connectors.NetSuite` (添付ファイルのフィールド)。
`.Server` は無印を参照しない (添付のフィールドは型の名前の文字で見る。Kintone と同じ)。無印の `InternalsVisibleTo` はテストだけ。

## ビルド・テスト

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.NetSuite.Server -m:1
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.NetSuite.Test -m:1
```

`.Designer` は WPF なので dotnet CLI ではなく VS の MSBuild でビルドする (`MSBuild.exe <csproj> -restore -m:1`)。

### GUI テスト (DesignerTest)

`Example/LowCodeApp.Designer` と `DesignerTest` も WPF なので VS の MSBuild でビルドする (DesignerTest をビルドすると Example のデザイナも先にビルドされる)。
テストの実行は別コマンドで `dotnet test --no-build`。MSBuild のパスは Visual Studio 2022 Professional の場合 (ほかのエディションは `Professional` を読み替える)。

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 "C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest/Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest.csproj -restore -m:1 -v:m -p:UseSharedCompilation=false
dotnet test Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.NetSuite.DesignerTest.dll --no-build
```

- 実行するとデザイナの画面が実際に立ち上がる (テストごとに起動して閉じる)。操作中はマウス・キーボードに触らない
- CLB のライセンスを登録したマシンで動かす (起動時のライセンス確認を通る前提)
- モックはテストのプロセスの中で Kestrel に立てる (127.0.0.1 の空きポート・テストの間だけ)。デザインのプロジェクトと鍵はテストごとの一時フォルダ
- 1 回の起動に上限 (120 秒) があり、超えるとそのテストが起動したデザイナだけを止める (プロセス名で一括に止めない)
- WebView (Blazor) の中は WPF のラッパーで触れないので、テーブルからのモジュール作成とデザインチェックは対象プロセスの中の API を直接呼ぶ
  (作成は DB から取り込むときと同じ変換 `DbColumnFieldConverter.ConvertForModule` + デザイナの保存。Example は最小構成で、Designer.Standard の「DB から取り込む」メニューは無い)
- メタ情報の更新の案内 (`DesignCheck_*`・3 件): モジュール (`DesignProject.WriteModule`) があってメタ情報のファイルが無い → デザインチェックが本体の「表が無い」1 件 + 案内 1 件・出力の一覧で案内の行をダブルクリックすると全体設定のタブが開きエラーにならない・更新すると 0 件 /
  更新したファイルで開き直す → 0 件 / 接続文字列が誤り (ClientId なし) → 開ける・デザインチェックに「接続文字列に誤りがあります」1 件 (案内は出ない)・その行のダブルクリックと更新のメニューでも落ちない (更新は MessageWindow のエラー)。
  写しの app.clprj の Versions は `Example/Design/app.clprj` から写す (無いとモジュールのあるプロジェクトを開くときにデザインの移行のモーダルが出て止まる)

### ブラウザのテスト (SeleniumTest)

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.NetSuite.SeleniumTest -m:1
dotnet test Codeer.LowCode.Blazor.Connectors.NetSuite.SeleniumTest --no-build
```

- ビルドすると Example の Server も同じ構成 (Debug / Release) でビルドされ、テストはその出力 (`bin/<構成>/net10.0`) を `dotnet` で起動する
- 一覧・検索はモックの初期データ (mock-data.json) を前提にしている
- 画面の変化は条件待ち (上限 30 秒 = `WebDriverManager.WaitTimeout`)。超えたらフリーズとして失敗にする。失敗するとスクリーンショットとサーバーの出力が残る
- ログインのテストはモックを https (ASP.NET Core の開発用証明書) で立てる。`dotnet dev-certs https --trust` 済みのマシンで動かす (OpenID Connect の discovery は https でしか読まれない)
- ログインの方式 2 (ユーザーモジュール = Employee) も動かす。Example はログイン (`LoginAccountStore` など) にコネクターを渡した `DbAccess` を渡す (`ModuleDataIO` と同じもの)

## 設計: 本体のコネクターの口に NetSuite をつなぐ

本体の `IDataSourceConnector` (core の `DataIO/Connectors/`) を実装する。本体はモジュールのデータソースがコネクターの受け持ちなら、SQL の代わりに
読み出し・件数・集計・書き込みの部品 (`ConnectorSelectQuery` / `ConnectorRowSource` / `ConnectorAggregateQuery` / `ConnectorInsertCommand` など) を組んでコネクターに渡す。
ホストは `new DbAccessor(dataSources) { Connectors = connections.Select(e => new NetSuiteConnector(e, metadataFile)).ToArray() }` でコネクターを渡す (デザイナは `NetSuiteDesignerInitializer.CreateConnectors`)。

```
ModuleDataIO (認可・インターセプタ・一覧/保存の組み立て = 本体のまま)
  └─ ModuleDataIOForDb
       └─ DbAccessor (GetConnector でデータソースを振り分け)
            ├─ NetSuite のデータソース → NetSuiteConnector → SuiteQlBuilder (読み出し・件数・集計) / REST (書き込み) → NetSuiteConnection
            └─ それ以外 → SQL (DbAccessor)
```

この形で得られるもの:

- 認可 (UserRead / DataRead 条件・フィールド権限)・インターセプタ (監査・編集履歴)・サーバー側スクリプト・リンクの結合が、DB のモジュールと同じ経路で効く。
  ブラウザから来るのは通常の検索条件と保存データだけで、SuiteQL・URL・レコード種別を直接指定する口は無い
- デザイナの「テーブルからモジュール作成」・列のツリーが、表の定義 (`GetTableDefinitionsAsync`) を返すだけで動く
- 設定は既存の DataSources に乗る (`ConnectionString` が `Provider=NetSuite;...`)。本体の設定の型もデザイナの UI も変えない
- 本体が渡す値 (条件・キー・書く値) は、表の定義が返した列の型の値 (真偽は bool・数は decimal / long など)。コネクターで型を読み替えない

### SuiteQL への読み替え (SuiteQlBuilder)

| 本体の部品 | NetSuite |
|---|---|
| `SelectAsync(ConnectorSelectQuery)` | SuiteQL。`Limit` / `Offset` は URL の limit / offset へ・日付と日時の列は `TO_CHAR` で決まった形に・並びの最後にいつも `主表.id` (明細の表は `主表.uniquekey`。並びに既にあれば足さない。Limit の有無によらない)。`IncludeTotalCount` なら同じ呼び出しの中で下の count の文も送って `TotalCount` に入れる (応答の `totalResults` は実物で確かめていない。`Docs/03` の Q-D6) |
| (件数) | 口には無い (本体は `IncludeTotalCount`)。内部の `CountAsync` (private) が `select count(*)` の SuiteQL で数える (件数つきの読み出し・書き込みの前の確かめ)。応答が空・数でなければ 0 と読まずに `NetSuiteException` |
| `AggregateAsync(ConnectorAggregateQuery)` | 集計の SuiteQL (下記の集計の並び・時差) |
| `InsertAsync(ConnectorInsertCommand)` | `POST record/v1/t` (REST の URL の t はメタ情報の名前。来た表の名前は大文字・小文字が違うことがある。`GetTableDefinitionAsync` は来た名前で定義を返す)。Location の末尾が Id (Id の列は `id` だけ) |
| `UpdateAsync(ConnectorUpdateCommand)` | `PATCH record/v1/t/{id}`。版・条件 (`ExpectedVersion` / `Where`。本体が付けるのは楽観ロックの版と論理削除のモジュールの「削除済みでない」だけ) があれば先に件数で確かめる (版の値が null なら `is null`)。書けたかを `ConnectorUpdateResult.IsUpdated` で返す |
| `DeleteAsync(ConnectorDeleteCommand)` | `DELETE record/v1/t/{id}` (本体は Id だけを渡す) |

- パラメータ: 文字は `?` + `params` (値はすべて JSON の文字列)。数値・真偽 (`'T'` / `'F'`)・日付 (`TO_DATE(...)`) は決まった書式のリテラルにして埋める
  (利用者の文字列は埋めない)。部分一致 (`ConnectorContainsCondition`) は `like ? escape '\'` (`IsNot` なら `not like`) で、`%` と `_` を `\` で逃がす
- 条件: 否定は本体が葉まで畳んで渡す (not の節は無い・and / or の子は空にならない)。葉はそのまま `in` / `not in`・`is null` / `is not null` (`ConnectorIsNullCondition`)・`exists` / `not exists`。
  比較・In・部分一致の値は null にならず、列が空の行は否定でも合わない約束なので、SuiteQL の「空との比較は偽」のまま書く。
  定数は本体が畳むので、来るのは Where の根の `ConnectorNoRowsCondition` (= `1=0`) だけ (全部の行は Where が null)
- 長い文字の項目 (メタ情報のファイルの `LongText`。下の「メタ情報のファイル」): SuiteQL は `=`・`<>`・大小・`in`・列どうしの `=`・`group by`・集計の関数を断る (400。実物で確認)。
  通るのは select・`like` / `not like`・`is null`・`order by`。そのため等しい / 等しくない / In / NotIn は、値の `%` `_` `\` を逃がした `like ? escape '\'` (全体一致) で書く
  (In は `or` でつなぐ・NotIn は `not like` を `and` でつなぐ。`=` も `like` も大文字・小文字を区別するので意味は同じ。実物で確認)。
  大小の比較・列どうしの比較 (結合 = LinkField の結び付きの両側・exists の結び付きの両側)・集計の軸 / 値 / 表示名は、送る前に `NotSupported` ("long text field")。部分一致・空の判定・並び・書き込みはほかの文字の項目と同じ
- SuiteQL に列が無い項目 (メタ情報のファイルの `NotInSuiteQl`。計算値・住所を展開した項目・値を保存しないカスタム項目など) は、REST で読む列にする (`RawDbTypeName` が `REST ` で始まる = `NetSuiteConnector.RestColumnTypePrefix`)。
  読む列にあれば SuiteQL の文には入れず、明細の列と同じ読み出し (`ReadRecordColumnsAsync`。行ごとに REST の GET 1 回) から値を取る (`ToRestColumnValue`: 参照・選択は id・日付は DateOnly・日時は UTC・入れ子のレコードと配列は空)。
  書き込みはほかの項目と同じ (REST の本文に入れる)。条件・並び・集計・結合 (結び付きの列・結合先の列として読む) は送る前に `NotSupported` ("read through REST")。
  REST が GET を断る取引 (ロックされた取引) では値は空。明細の表 (`<取引>_<明細>`) は SuiteQL の行だけで作るので、SuiteQL に列が無い項目は列にしない (名指しすると `NotSupported`)
- 表は、どの階層 (副問い合わせ・結合) でもメタ情報のファイルにあるもの (レコードと取引の明細の表) だけ。無ければ要求を送らずに `NetSuiteException` (`NotFound`。メタ情報の更新・デザインの配り直しを案内)
- 結果: SuiteQL は値を文字列で返し、null の列を省く (行は名前がキー)。select の項目は読む列の番号の別名 (`c0, c1, ...`) にし、その番号で `ConnectorSelectQuery.Columns` の順の配列に置く (列の種類に合わせた型)
- 取引のレコード (salesorder など): from / join の表を `(select nsh.<使う列>, ... from transaction nsh where nsh.type = '<種別>') <別名>` に置き換える
  (列は文の中で使われているものだけ。`select *` の派生表は実物で一部の列を外から読むと 500 になる)。
  ヘッダの部門 (department) と場所 (location) は `transaction` でなく取引の主の行 (`transactionline` の `mainline = 'T'`。取引に 1 行) が値を持つので、
  使うときは派生表の中で主の行を結合して読む (`_mainLineColumns`。実物で REST と一致を確かめた取引・項目だけ)。作成元 (createdfrom) も主の行が持つが、
  主の行に値があるのに REST が返さない取引 (見積・受注など) があるので、値の入った取引で一致した取引 (請求書・クレジットメモ・受領) だけ載せている。
  `transaction` での列の名前が REST の項目の名前と違う項目 (営業担当 salesrep → `employee`・受注と発注の状態 orderstatus → `status`・請求書の入金済みと残額 → `foreignamountpaid` / `foreignamountunpaid`) は、
  派生表の中で `nsh.employee salesrep` のように REST の項目の名前を付ける (`_headerColumnNames`。これも実物で一致を確かめた取引・項目だけ。派生表の外はどの列も REST の項目の名前で読む)。
  どちらの対応表にも無い取引・項目は、メタ情報の更新で「SuiteQL に列が無い」と分かれば REST で読む列になる (検索・並べ替え・集計には使えない)。対応表に足したら、メタ情報を更新すると SuiteQL で読む列に変わる。
  種別は組み込みの対応表 (`SuiteQl._transactionTypes`。salesorder = SalesOrd など・大文字小文字を区別しない)。メタ情報の名前・定義・書き込みは REST のレコード名 (小文字) のまま
- 明細の列 (`NetSuiteFieldKind.Sublist`。下記): SuiteQL の select から外し、主表の id を必ず読む (本体が select していなければ `主表.id as nsxid` を足して結果からは外す)。
  行ごとに `GET record/v1/{type}/{id}?expandSubResources=true` を同時実行の枠の中で並べて送り、明細を行の JSON 配列 (文字列) にして返す。
  主表の select の項目に素の列として書かれたときだけ受け付け、結合先の表・条件・並び・集計に出たら `NetSuiteException` (`SublistNotSupported`)
- 日時の列: select・部分一致・集計・結合では `別名.列` を `SYS_EXTRACT_UTC(別名.列)` にする。SuiteQL の日時は連携用のユーザーの時刻帯で読み書きされるので、UTC に直してから扱う (時差を数で持たない)。
  値との比較・In・空の判定 (`is null`)・並び (order by) は列をそのまま (`SuiteQlBuilder.ComparableExpression`) にし、比べる値を `FROM_TZ(TO_TIMESTAMP('UTC の日時', 書式), 'UTC')` にする
  (同じ列の `SYS_EXTRACT_UTC` が select と where の両方にあると SuiteQL が 400 で断る。2026-11-30 に取引の派生表で実物確認。比べる時点・空かどうか・時点の順は同じ)
- 集計の区切りの時差 (`UtcOffsetMinutes`) は日数の数 `((n) / 1440)` にして足す (`NUMTODSINTERVAL` は SuiteQL に無い。実物で 400)
- 符号: SuiteQL の値が REST と逆になると実物で確かめた列は `(- 別名.列)` にして読む (select・条件・並び・集計で同じ式 = 一覧・詳細・集計で値が揃う)。
  明細の表は `_reversedLineColumns` (受注・請求書・見積・商談の quantity / amount / grossamt / tax1amt)、ヘッダは `_reversedHeaderColumns` (仕入請求・クレジットメモの total / taxtotal)。
  発注のヘッダの合計は取引によって同じものと逆のものがあり、決まりが分からないのでそのまま返す
- 集計の並び: 本体が段 (`ConnectorAggregateOrder` の派生) に分けて渡すので、順に select の項目の番号で並べる
  (SuiteQL は集計の項目の別名・式での並びを受け付けない。グループの項目の別名は受け付ける)。
  軸が空か (`ConnectorGroupEmptyLastOrder`) = `z{i}` (`case when 軸 is null then 1 else 0 end`)・候補の順 (`ConnectorGroupListOrder`) = `r{i}` (`case when 軸 = 値 then 位置 ... else 候補の数 end`。値は軸の列の型で来るので、数の列は数・文字の列は '文字' で書く。項目と group by に 2 度出るので ? にしない)・
  軸の値 (`ConnectorGroupValueOrder`) = `g{i}`・集計した値 (`ConnectorMeasureOrder`) = `m{i}`・軸の表示名 (`ConnectorGroupDisplayOrder`) = `d{i}` (`ConnectorAggregateGroup.DisplayColumn` の列の `min(...)`。軸の値が同じ行では同じ値。結果は `GroupDisplayValues` で返す)
- 結合: 本体が数と文字の結合と判定したもの (`ConnectorJoin.CompareAsText`) は両辺を `CAST(... AS VARCHAR(255))` にして比べる (メタ情報の型では判定しない)
- 明細の表 (`<取引>_<明細の列>`。下記): from / join の表を
  `(select tl.<使う列>, ... from transactionline tl inner join transaction t on t.id = tl.transaction where t.type = '<種別>' and tl.mainline = 'F' and tl.taxline = 'F') <別名>` に置き換える
  (`tl.*` の派生表は実物で外から集計すると 400 / 500 になる)。
  書き込み (insert / update / delete の対象) は `NetSuiteException` (`NotSupported`。読み取り専用・親の明細の列で書けと言う)

明細の表 (明細をまたぐ検索・集計用。読み取り専用):

- 名前は `<取引のレコード名>_<明細の列名>` の小文字 (`salesorder_item`)。親が取引の対応表にあり、その明細が列 (`Sublist`) のとき、メタ情報の更新で親と一緒にファイルに入る
- メタ情報の更新で、明細の表と同じ名前のレコードがあれば明細の表を採る (`_` で割らないので `customrecord_x` のような名前とは突き合わない)
- 列: `uniquekey` (文字列。Id に結ぶ)・`transaction` (参照。親)・`linesequencenumber` (整数)・行の項目 (REST 名の小文字。`line` は除く)
- `GetCustomTableDefinitionsAsync` には親の後ろに並べる。メタ情報のファイルには `Parent` / `Sublist` つきで保存する

明細の列 (親の列として見せる明細):

| 本体 | NetSuite |
|---|---|
| 読み出し (select の項目) | 上記。値は `[{"line":1,"item":"5","item_refName":"...","quantity":2,...}, ...]` |
| 作成 (INSERT の値) | POST の本文に `"<明細>":{"items":[...]}`。定義にある行の項目だけを変換 (参照 → `{"id"}`・時差の無い日時は UTC として `Z`)。`_refName`・定義に無いキー・`line`・null は送らない。空の配列 / null なら明細ごと省く |
| 更新 (UPDATE の値) | 今のレコードを GET して `line` で突き合わせる。変わった行は `line` + 変わった項目 (空にした項目は null)、`line` の無い行は新しい行。消えた行があれば `?replace=<明細>` にして残す行を全部並べる (変わっていない行は `{"line":n}`)。差が無ければ明細を送らず、何も変わらなければ PATCH しない (1 件更新として返す)。本体の項目と明細は 1 回の PATCH |

- 行の JSON のキーは REST の項目名そのまま。日付は `yyyy-MM-dd`、日時は REST の値のまま (`Z` つき)、参照はキーに id の文字列 + `<キー>_refName` に表示名。`line` はそのまま。行の中の入れ子 (サブレコード・明細)・links は入れない
- 比べるときは揃えてから: 参照は id、数値は decimal、日時は同じ瞬間か、日付は日
- 今の明細に無い `line` の行・同じ `line` の 2 つ目は新しい行として送る (別の画面で消された行を戻す = 後勝ち)
- 後勝ち: 読んでから保存するまでに NetSuite で変わった明細は、送った内容で上書きされる (送らなかった行・項目はそのまま。消えた行があるときは replace なので、その間に足された行も消える)
- **明細の列のあるモジュールに AutoSubmitField を置かない** (制限。Docs・SpecDocs に書いた。2026-11-20 に画面のモジュール + 本体の ModuleDataIO + モックで再現: 行を足して自動保存 → 項目を変えて自動保存で、明細が 1 → 2 → 3 行)。
  本体の軽い保存はレコードを読み直さず、列モードの ListField は保存後も行を変更ありのまま残して次も明細の全量を送る (本体 `ListField.AcceptChanges` のデータオーナーモード)。
  足した行は `line` を持たないので次の保存でまた新しい行になる。防げない理由: 行の同一性は NetSuite が付ける `line` だけで、それまでは「前に足した行の再送」と「同じ内容の行をもう 1 つ足した」を見分けられない
  (同じ値の今の行を探して省く推定は、利用者が同じ品目・数量の行を本当に 2 つ足したときに行を落とす)。行に識別子を持たせるには NetSuite 側に行の項目を足す必要がある

本体が渡す部品の形が変わるとここが壊れる。`Test/NetSuiteConnectorTest` は本体の `ModuleDataIO` を実際に通しているので、本体のパッケージを上げたらこのテストで確かめる。

### 取引の添付ファイル (files)

取引のレコードに付いた File Cabinet のファイルを、取引の仮想の列 `files` (`NetSuiteFieldKind.Attachments`) として見せる。使うのは標準の REST だけ (RESTlet・SOAP は使わない)。

| 本体 | NetSuite |
|---|---|
| 読み出し (select の項目) | SuiteQL からは外し (主表の id を読む。明細と同じ `nsxid`)、読んだ行の全部を **保存検索 1 回** (`GET query/v1/savedsearch/{id}/result?limit=&offset=` を `hasMore` が false になるまで) で引き当てる。値は `[{"id","name","size","type"}]` (size・type は列の設定があるときだけ)、無ければ null。結果は持っておかない |
| 作成 (INSERT の値) | レコードを POST してから、`base64` の要素を 1 つずつ `POST document/v1/file/` (multipart: `attributes` = `{"isLink":false,"fileName","folder":{"id"}}` + `data`。204 の `x-ns-link` の末尾がファイルの ID) → `POST record/v1/{type}/{id}/!attach/file/{fileId}`。`deleted` の要素は見ない |
| 更新 (UPDATE の値) | 本文を PATCH (変わった項目が無ければ送らないが、レコードがあることを確かめる) → 足す (作成と同じ) → 外す (`!detach`)。外すのは、保存の直前に保存検索で読んだ「そのレコードのファイル」に ID が一致するものだけ |
| 削除 | 何もしない (File Cabinet のファイルは残る) |
| ダウンロード | `NetSuiteAttachments.GetAttachmentAsync(db, io, designData, module, id, field, fileId)`: db のコネクターが `NetSuiteConnector`・型の名前・DbColumn が添付の列・Id の DbColumn が `id`・保存検索の設定を確かめ、`io.GetListAsync` (Id の一致・SelectFields はそのフィールド = 本体の行と項目の権限が効く) で読んだ値にその fileId があるときだけ `GET document/v1/file/{id}/content`。どこで失敗しても null |

- 列は取引の対応表にあるレコードだけ (明細の表・取引でないレコードには無い)。メタ情報のファイルには書かず、ファイルを読むときに足す (`AddAttachmentsField`。同じ名前の項目があれば足さない)。`RawDbTypeName` は `netsuite_files`、.NET の型は string
- 本体は値が null の項目を読んだデータに入れない (ファイルの無い取引の `Fields` には添付のキーが無い)
- 条件・並び・集計・結合先の表に出たらエラー (明細と同じ `SublistNotSupported` の形で "attachments column")
- 値の形が違う (配列でない・名前が無い・名前に制御文字・base64 でない・空のファイル・外す ID が数でない) ときは何も書かずに `InvalidRequest`。
  multipart の data のファイル名は `"`・`\`・制御文字を `_` にした名前 (本当の名前は attributes の `fileName`)。足すファイルがあるのに `AttachmentFolderId` が無ければ、何も書く前にエラー
- 413 (10 MB 超) は `InvalidRequest` で「10 MB」と言う。`x-ns-link` が無ければ `WriteResultUnknown`
- 途中の失敗: 書き込みはやり直さず、登録したファイルも消さない。NetSuiteException 以外の例外 (取り消しを含む) も結果不明 (`WriteResultUnknown`) として同じエラーに包む。`NetSuiteException.RecordId` (取引の ID)・`UnattachedFileIds` (登録したが添付していない / 添付できたか分からないファイル)・メッセージに添付できたファイル・送っていない数。
  Example の `ExceptionHandlerUtils` が「開き直して確かめ、足りない分だけ足し直す」の文言にする
- 保存検索の行: 親の列が無い行はエラー (列の名前の設定の誤りを 0 件にしない)・ファイルの ID の無い行は飛ばす・同じ (親, ファイル) は 1 つに。列は大文字小文字を区別せずに探す。値が `{id, refName}` なら名前・種類は refName、ID は id。
  失敗・`items` が無い・続きありで 0 行・1000 ページ超はエラー (0 件にしない)

画面のフィールド (無印のパッケージ) は Kintone の `KintoneAttachmentsField` の写し (fileKey → id・「消す」→「外す」)。`AcceptChanges` (読み直さない保存の後) も同じ: 送った追加は名前と大きさだけにし (ID が無いので外せない・ダウンロードできない)、送った外す分は消す。
送った追加を送信の間に画面で取り消していても、サーバーには付いたので名前だけの行として出す。

### 名前の対応

- 表名 (モジュールの DbTable) = REST のレコード名
- 列名 (DbColumn) = REST の項目名の小文字。SuiteQL にはそのまま使い、書き込みでは定義 (`NetSuiteFieldDefinition.RestName`) で REST の名前に戻す
- 取引のレコードも表名は REST のレコード名。SuiteQL の `transaction` 表と種別の条件はコネクターが読み替える (上記)。対応表に無い取引は SuiteQL で `<レコード名>` の表として送る
- 明細 = 親の列。列名は REST の明細名の小文字、.NET の型は string、`RawDbTypeName` は `CLOB`。行の項目は列にせず、行の JSON のキー (REST の名前のまま) にする
- 明細の表 = `<取引のレコード名>_<明細の列名>` (小文字)。列名は `transactionline` の列名 = 行の REST の項目名の小文字 (未検証。下記)
- 明細として扱うのは、行に `line` の項目がある明細だけ。メタデータはその場に書かれた形 (`{properties:{items:{type:array,items:{properties}}}}`) と `$ref` (…Collection → items → …Element) を受け、
  `$ref` は同じ metadata-catalog から読む (たどる回数に上限 4)。読めなければ列にしない。メタ情報のファイルにも行の項目を保存する (`Fields`。無い古いファイルも読める)

### 接続 (NetSuiteConnection)

- 長生きのオブジェクト (トークン・同時実行の枠を持つ)。`FromDataSources` は設定が同じなら同じ接続を返す。`NetSuiteConnector` (と渡す `DbAccessor`) は要求ごとに作ってよい
- 定義は持たない。実行時の定義はメタ情報のファイル (下記) から読み、NetSuite に取りに行くのはメタ情報の更新 (`FetchRecordDefinitionsAsync`) のときだけ

### ログインした人の権限で読み書きする (NetSuiteUserAccess・2026-12-14)

`NetSuiteLogin.UseUserAccess` (既定 false) が true のときだけ働く。オフなら何も変わらない (ログインの scope も `openid email` のまま)。

- ログインの scope に `rest_webservices` を足す (`NetSuiteLoginProvider`)。Extras の外部ログインは `SaveTokens = true` なので、アクセストークン・リフレッシュトークンはアプリの Cookie の認証プロパティに入る。Extras・本体は変えていない
- `NetSuiteUserAccess.Apply(接続, IHttpContextAccessor)` が `NetSuiteConnection.ForUser` で接続の写しを作る (HTTP の接続・同時実行の枠・M2M のトークンは元と共有。列の有無の控えは共有しない)。誰のトークンで送るかは送るたびに要求を見て決める
- 利用者のトークンを使うのは「その要求の利用者が決まっていて (`HttpContext.User` が認証済み)・`idp` のクレームがこのプロバイダーの名前」のとき。それ以外は M2M。
  このプロバイダーでのログインなのに Cookie にアクセストークンが無い (設定をオンにする前のログイン・ネイティブアプリのチケットでのログイン) ときは、M2M に落とさず Authentication の例外 (2026-12-16 に変更。前は M2M)。
  認証の処理の途中 (Cookie の照合 `OnValidatePrincipal`・外部ログインのユーザーの解決) は利用者がまだ決まっていないので M2M になる (ここで Cookie を読みに行くと認証が再入する)
- 要求の外で続く処理のうち、利用者の依頼で自由に読むもの (AI チャットのエージェント) は、その利用者のトークンで読む (2026-12-16): 認証の後のミドルウェアが要求のたびに `RememberAsync(HttpContext)` で利用者 ID → トークンをメモリに控え、`ApplyRemembered(接続, userId)` の接続が送るたびにそれを引く (Example は `new DataService(userId, asSignedInUser: true)` = AIChatAgentTable)。
  控えはログアウトでは消さず (ログアウト後も動いている処理を連携用のロールに落とさない)、その利用者がほかの方法でログインした要求で消す。アプリが決めた処理 (ジョブ・意味検索の再索引) は M2M のまま
- 取り直し: 期限の 2 分前、または 401 で断られたら、リフレッシュトークンで取り直す (同じログインの並んだ要求は 1 回だけ)。取り直したトークンはメモリに持つ (Cookie は書き換えない。鍵はリフレッシュトークンのハッシュ・8 日で捨てる)。
  サーバーを再起動すると控えは消えるが、Cookie のリフレッシュトークンで取り直すので続けて使える
- 取り直せない (リフレッシュトークンの期限切れ・取り消し) ときは `NetSuiteErrorKind.Authentication` の例外 (ログインし直しを求める文言)。**M2M には落とさない** (その人の権限で読む設定なのに、連携用のロールで読んだ内容を返すことになる)
- ログインの設定とデータソースの `ServiceUrl` のホストとポートが同じときだけ (別のアカウントのデータソースへ利用者のトークンを送らない)
- モック: scope に `rest_webservices` のあるログインのアクセストークンで REST を呼べ、リフレッシュトークンを返す (`grant_type=refresh_token`)。誰のトークンで届いたかは `MockNetSuite.RequestEmployees`。モックは権限の違いは再現しない (誰のトークンでも同じデータ)
- テスト: `MockUserAccessTest` (トークンの選び方・取り直し・設定)・`NetSuiteLoginTest` の最後の 1 件 (実際の ASP.NET Core のログインから一覧の読み出しまで)
- **実物では未検証** (検証計画 `Docs/06` の T-M01)。先方の検証用の環境に認可コード方式のインテグレーションレコードが無い。確かめること: 利用者のトークンで SuiteQL と Record の両方が通るか・ロールによる見え方の違い・リフレッシュの応答の形 (新しいリフレッシュトークンを返すか)・リフレッシュトークンが切れたときの応答 (400 / 401 のどちらかとして扱っている)・メタ情報に在る項目がその人のロールで見えないときの応答

### メタ情報のファイル (NetSuiteMetadataFile)

- `netsuite.<データソース名>.metadata.json` (名前は文字 (日本語なども含む)・数字と `_` `-` `.` 以外を `_` に。OS に依らない)。デザインのプロジェクトのサーバー専用ファイル (core の `WriteProjectServerFile` / `ReadProjectServerFile`)。
  App.zip に入って配られ、Web アプリは `GetServerFile` で読む (画面へ送るデザインには載らない)。中身はレコードと項目の定義だけ (接続の情報・鍵は入らない)
- 出所は 2 つ: `FromProject(プロジェクトのフォルダ)` (デザイナ) / `FromDeployedDesign(デザインの配置先 = DesignFileDirectory)` (Web アプリ)。どちらも必須 (NetSuite から直接読む口は無い)
- 書き出し `UpdateAsync(接続, プロジェクトのフォルダ, 進み具合の知らせ先, 中止の合図)`: 進み具合 (`NetSuiteMetadataProgress`) はレコード種別を 1 つ読み終えるたび (最初に数だけを 1 回)。続けて項目を確かめる間は `IsCheckingFields` が true で、列のまとまりを 1 つ確かめ終えるたび (数は 0 から数え直す)。
  中止はまだ始めていないレコード種別を読まずに `OperationCanceledException` (送った要求は応答まで待つ・ファイルは変えない)。デザイナは `NetSuiteMetadataUpdateWindow` (モーダル) で出す。
  レコード種別の一覧 (`GET record/v1/metadata-catalog`) の全部から、SuiteQL で読めるレコード (`select id from <名前>` を 1 件で試す) と取引の対応表にある取引を取り込む。
  表名は一覧の名前の小文字。定義が読めない・SuiteQL に表が無い (400 / 403 / 404) ものは飛ばし、それ以外の失敗は止めて前のファイルを残す。名前順・明細の表は親の後ろ。同じファイルへの更新はプロセスの中で順に
- 項目を SuiteQL で確かめる (`NetSuiteConnection.CheckSuiteQlColumnsAsync`。定義を全部読んだ後。進み具合は `IsCheckingFields` が true): REST のメタデータにある項目が SuiteQL の列として読めるとは限らず
  (値を保存しないカスタム項目・REST と名前が違う標準の項目)、長い文字の項目は SuiteQL で使える演算が少ない。どちらもメタデータからは分からないので、問い合わせて印を付ける。
  - 対象: キーの列・明細の列・添付の列を除く全部の項目。読む表と列 (`NetSuiteRecordDefinition.GetSqlTable` / `GetSqlColumn`。読み出しの文と同じ。取引のヘッダは `transaction` (一部は名前が違う)・主の行の列と明細の表は `transactionline`) ごとにまとめる (取引どうしで同じ列は 1 回)
  - 在るか: `select nsc.c1, nsc.c2, … from 表 nsc` を 1 行だけ (40 列ずつ)。断られた (400 / 500) まとまりだけ半分に分けて送り直す。1 列になって 2 回続けて断られ、その直後に `select nsc.id` が通ったら (2 回まで試す) 無い列 → `NotInSuiteQl`
  - 長い文字か (在った文字の列だけ): `select nsc.id from 表 nsc where 1=0 and (nsc.c = nsc.c or …)` (行は読まない)。断られたら同じに分けていく → `LongText`
  - 500 は NetSuite の側の不調でも返るので、障害を「無い」「長い文字」と書かない: 列を決める直前の `select nsc.id` が読めなければ、印を書かずに更新を失敗にする (前のファイルが残る・"Update the NetSuite metadata again")。
    始めに `select nsc.id` が 2 回とも読めない表は、取引でないレコードの表 (定義を読むときに読めた表) なら障害なので更新を失敗にする。
    取引の表 (`transaction` / `transactionline`。ここで初めて読む。ロールで読めない 403 / 404 も同じ) なら項目を確かめない (印なし)。ただし終わりにもう一度送って読めたら、始めの失敗は障害なので更新を失敗にする
  - 断られた以外の失敗 (403・通信など) は更新の失敗。印はファイルの項目の `NotInSuiteQl` / `LongText` (true のときだけ書く)。印の無い前の版のファイルは全部「在る・長い文字でない」と読む (そのときの無い列は下の `FindUnknownColumnsAsync` が名指しする)
  - `NotInSuiteQl` の項目は、レコードでは REST で読む列になる (上の「SuiteQL への読み替え」)。明細の表では列にしない
  - デザイナ: 一覧のレイアウトが読むフィールド (セル・データだけのフィールド・セルに出す詳細のレイアウト) に REST で読む列のフィールドがあると、`NetSuiteDesignerInitializer.CheckRestColumnsInList` が
    一覧のレイアウトごとに 1 件「行ごとに NetSuite を 1 回呼ぶので遅くなる」と指摘する (コード `NetSuiteDesignerInitializer:1`。その一覧のレイアウトの `SuppressedDesignChecks` で抑止できる)。詳細のレイアウトには出さない。
    REST で読む列かは表の定義の `RawDbTypeName` の印で見る (デザイナは `.Server` の internal を見ない)
  - 費用: 確かめた環境 (レコードが数百・項目が数万) で、更新が 2 分台 → 10 分ほど (要求は数百 → 数千)
- SuiteQL だけで読む表 (`netsuite.<データソース名>.tables.json`。`GetQueryTablesFileName` / `ParseQueryTables`): REST のレコードが無い表は metadata-catalog に出ないので、メタ情報の更新では取り込めない。
  利用者が同じ置き場に書いたファイル (`{"Tables":[{Name, Key, Fields:[{Name, Kind, Required, LongText}]}]}`。コメント・末尾のカンマ・BOM を許す) を、`Load` がメタ情報のファイルと合わせて 1 つの定義にする (`Create`。同じ名前はメタ情報のレコードを採る・一覧の最後に並ぶ)。
  定義は `NetSuiteRecordDefinition.QueryKey` (行を指す列。省くと id) を持ち (`IsQueryTable`)、SuiteQL の同じ名前の表をそのまま読む (`GetSqlTable` / `GetSqlColumn` は名前のまま・添付の列なし・項目は全部 SuiteQL の列)。
  `KeyColumn` が `QueryKey` を返すので、ページングの並びの最後と、無い列の名指し (`FindUnknownColumnsAsync` の「必ず在る列」) はその列。書き込みは送る前に `NotSupported` (`GetWritable`)。
  メタ情報の更新はこのファイルを読まない・書かない (項目の確かめもしない)。書き誤り (読めない JSON・名前に使えない文字・`Key` の列が `Fields` に無い・重なり・取引のレコードの名前・明細 / 添付の種類) は、ファイル名と場所を入れた `NetSuiteException`。
  数の列と文字の列の LinkField は本体が `CompareAsText` にして両辺を CAST で比べるが、実物でこの種の表の結合が 400 になった例がある (2 段の結合)。文書では結ぶ列を文字どうしにそろえるよう案内している。テスト: `MockQueryTableTest`
- 読み込みの持ち方: 出所 + ファイルごとに解釈した結果を static に 1 つ持つ (変えない値なので並行に読んでよい)。配られたデザインは App.zip の更新日時と大きさが変わったときだけ開き直す (要求ごとに zip を開かない)。
  プロジェクトはファイルの中身を読んで前と同じなら解釈し直さない。アクセサは 1 回の操作の中で同じ中身を使う
- ファイルが無ければ表は 0 件。ファイルに無い表を求めるとエラー (デザイナ = メタ情報の更新を、Web アプリ = 更新してデザインを配り直すことを案内)
- デザイナ: NetSuite のデータソースを使うモジュールがあるのに表が 1 つも読めない (ファイルが無い) と、`NetSuiteDesignerInitializer.CheckMetadata` (カスタムのデザインチェック) がデータソースごとに 1 件「NetSuite のデータソース '…' のメタ情報がありません。メニューの Tools > NetSuite のメタ情報を更新 を実行してください。」を出す (本体のチェックは「テーブルが存在しません」とだけ言うため)
- デザイナ: 接続文字列が誤っているデータソース (読み取り・検証 = `Validate` で落ちるもの) は `CreateConnectors` が飛ばす (`GetValidConnections`。例外にするとプロジェクトを開いた時点でデザイナが落ちるため)。開くと本体の「データベース '…' へ接続できません。」のトースト。モジュールが使っていれば `CheckMetadata` が「NetSuite のデータソース '…' の接続文字列に誤りがあります: <検証の文言>」を 1 件出し (`CreateSettingsError`)、メタ情報の案内は出さない。メタ情報の更新は検証の文言のエラー (MessageWindow)
- 本体も表の定義を static に持つので、Web アプリで項目の変化を反映するには配り直しのあとアプリの再起動が要ることがある (未確認)
- 再試行: 読み出しは 429 / 502 / 503 / 504 / 通信失敗を 3 回まで。書き込みは 429 だけ。401 はトークンを取り直して 1 回。
  書き込みを送ったあとの通信失敗と、書き込みへの 503 以外の 5xx は `WriteResultUnknown` (実行されたか分からないので、やり直さない)。
  ただし本文のある書き込み (作成・更新・ファイルの登録・添付の付け外し) は、つながる前の失敗 (`HttpRequestException.HttpRequestError` が NameResolutionError / ConnectionError / SecureConnectionError / ProxyTunnelError) なら送られていないので
  `ServiceUnavailable` の "Could not connect to NetSuite, so nothing was sent."。本文の無い要求は、送った後の切断を SocketsHttpHandler が自動で送り直し、
  その送り直しの接続の失敗が同じ分類で上がってくる (本物のソケットで確認済み)。そのため本文の無い POST (添付の付け外し) には空の本文 (`ByteArrayContent([])`。送る内容は同じ `Content-Length: 0`) を付けて送り直しを止める。
  本文を付けられない DELETE (`request.Content == null`) だけは、つながる前の失敗・TLS の失敗でも結果不明のまま。分類の無い例外 (送信を差し替えたとき)・タイムアウト・IOException も結果不明
- TLS の握手の失敗 (`HttpRequestException` の Inner が `AuthenticationException`) は読み出しでもやり直さず、専用のメッセージの `ServiceUnavailable` (トークンの取得で起きても同じ。DELETE は上のとおり結果不明)
- 既定の `HttpClient` は `SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = 5 分 }`。3xx は従わない。読み出し・トークンの要求への 3xx は `InvalidRequest` ("the server returned a redirect")、書き込みへの 3xx は返した側が処理していないと言い切れないので `WriteResultUnknown` ("... to a write request. Whether it was processed is unknown.")。送信を差し替えたときは差し替えた側の挙動
- 通信の失敗の文言に .NET の例外のメッセージ (ホスト名 = アカウント ID が入りうる) を入れない。詳細は `InnerException` だけ
- `TimeoutSeconds` は `int.MaxValue / 1000` (2147483) までを `Validate` で確かめる (超えると `HttpClient.Timeout` の ArgumentOutOfRangeException になるので、設定のエラーの NetSuiteException にする)
- 例外に秘密鍵・トークン・接続文字列を入れない

## 決めてあること (2026-11-13)

仕様の自然さで決めた。蒸し返すときは理由ごと見直す。

- **保存はデータソースごとに確定する。1 回の保存に NetSuite のレコードが複数ある・DB と混ざる要求を、書く前に拒否しない。**
  本体の `DbAccessor` はデータソースごとに別のトランザクションを順にコミットするので、DB を 2 つ使う保存も全体では原子的でない。
  NetSuite は「1 件ごとに確定するデータソース」として同じ並びに置く。拒否すると、NetSuite のレコード + DB の編集履歴・監査のような普通の組み合わせが使えなくなる。
  補償 (失敗したら作ったレコードを消す・値を戻す) はしない (補償自体が失敗しうる・消したレコードは同じ ID で戻せない)
- **メタ情報はファイルに一本化し、`Records` (扱うレコードの指定) は無くした** (ユーザー指示 2026-11-13)。メタ情報の更新でアカウントのレコードを全部取り込む (遅くてよい)。
  対応表に無い取引は SuiteQL で読めないので出さない
- **`DataSourceType` は `Connector` と書かせる** (本体の enum の「SQL の DB ではないデータソース」。2026-12-01 ユーザー指示で本体に新設。それまでは `Oracle` と書かせていた)。本体の enum に NetSuite という値は足さない (どのコネクターも `Connector`。NetSuite かどうかは `ConnectionString` の `Provider=NetSuite;`)。`DbAccessor` はコネクターのデータソースを SQL のデータソースとして返さない (`GetDataSource` は null)。日時の列の SaveAsUtc の既定オンは種別に頼らない (表の定義の `IsUtcInstant`。RawDbTypeName は `DATETIME`)。種別を見るのはデザイナの SQL 向けの機能 (DDL・AI の SQL・QueryField の型・SQL の実行) だけで、コネクターのデータソースでは使わない
- **モジュールの Id は常に internal ID。** 外部 ID を鍵にした Upsert は提供しない
- **集計は DB のモジュールと同じに動かす** (本体の集計の部品 `ConnectorAggregateQuery` を SuiteQL にする)
- **OptimisticLockingField は対象外。** REST に条件つきの更新が無い。コネクターに来る削除は Id だけ、更新に付く条件は版と「削除済みでない」だけで、条件があれば先に読んで確かめるだけ (確かめてから書くまでの間は防げない)。
  データの書き込み条件 (DataWriteCondition) は本体が保存の前にレコードを読んで確かめる (同じく、確かめてから書くまでの間は防げない)
- **デザイナも Web アプリもメタ情報をファイルから読む** (ユーザー指示 2026-11-13)。プロジェクトのサーバー専用ファイル `ServerFiles/netsuite.<データソース名>.metadata.json` (`NetSuiteMetadataFile`)。
  NetSuite に取りに行くのは Tools > NetSuite のメタ情報を更新 のときだけ。ファイルが無ければ表は 0 件 (自動では取りに行かない)。
  狙いは「プロジェクトを開くたびの重い取得を無くす」「オフライン・鍵なしでもデザインできる」「実行時に定義を取りに行かない」。headless の CLI も同じファイルを読む (更新の CLI は無い)。
  Web アプリはデザインと一緒に配られたファイルを読む (メタ情報を変えたらデザインを配り直す)
- **列の定義の IsNullable はメタ情報の必須 (required) のまま返す** (2026-12-01。id は常に null 可)。本体はコネクターの列の空の値を型の既定値に置き換えない (null のまま来る) ので、正直に返してよい。デザイナが必須を提案する。最後に必須を確かめるのは NetSuite の保存
- **Starter (ホストのテンプレート) には組み込まない。** 特定の外部サービス向けなので、使うアプリが 2 行足す
- **取引のレコード: 利用者が書く表名は常に REST のレコード名。** SuiteQL の `transaction` 表・種別の条件との違いはコネクターが吸収する
- **明細 (サブリスト) は親の列として見せる。** 本体の列モードの一覧 (`ListFieldDesign.DbColumn` = 明細の列) で親のモジュールの中に並べ、行の JSON と REST の明細の本文の変換はコネクターがする。
  明細をまたぐ検索・集計は、読み取り専用の明細の表 `<取引>_<明細の列>` (`salesorder_item`。SuiteQL の `transactionline` を読む) を別に見せて行う。
  書き込みは親の明細の列だけ (明細の表に書くとエラー)。取引でないレコードの明細には表を作らない (SuiteQL で読む表が無い)
- **明細の表は `SuiteQl._lineSublists` に載せた取引の `item` だけ** (2026-11-20。レビュー指摘 2)。`transactionline` は明細の種類で行を分けずに読むので、
  明細の種類が 1 つに決まる取引だけにした。品目と経費の両方を持つ取引 (発注・仕入請求など)・仕訳・ほかの明細は表にしない (親の明細の列としては読み書きできる)。
  前の版が書いた余計な明細の表はファイルから読まない (`NetSuiteMetadataFile.Parse`)
- **明細の同時編集** (2026-11-20。レビュー指摘 1): 読んだ行に、読んだときの `line` の並びを `_readLines` として入れる (本体は結び付けていないキーを保存まで残す)。
  保存のとき、読んだ後にほかで足された行は残す (消す行があるときの replace に `{"line":n}` で付ける)・ほかで消された行を残した / 変えた保存は `Conflict` (何も送らない)・
  同じ `line` が 2 つあれば入力のエラー。同じ行の同じ項目は後勝ち。読んだときの行が分からない (読んだ明細が空・全部消した) ときは、要求の行が明細の全部になる (制限として文書に書いた)
- **選択肢: 相手がレコードなら参照 (いまと同じ)。固定の選択肢はメタ情報のファイルの項目の `Choices: [{Value}]` に持ち、SpecDocs で AI に Enum の定義へ写させる** (2026-11-20。Pleasanter / Kintone と同じ見せ方)。
  読むのはメタデータの文字の項目の `enum` と、選択の項目 (`{properties:{id, refName}}`。`$ref` の先も) の `properties.id.enum`。表示名はメタデータに無いので `DisplayText` は持たない。
  選択の項目は Reference として `{"id"}` で書く。実行時には使わない (値の確かめは NetSuite に任せる)。
  本体の `DbColumnDefinition` に選択肢を持つ口が無いので、デザイナのテーブルの定義には出ない (Pleasanter と同じく AI がファイルを読む)
- **読み取り専用の項目はメタデータの `readOnly: true` で見分け、ファイルに `ReadOnly: true` で持つ** (2026-11-20)。作成では送らない・更新の対象に入っていたら送る前にエラー (Pleasanter と同じ。
  作成で送らないのは、レコードのコピーが作成日時などを写しても保存できるようにするため)。明細の行の項目は、足した行でも今ある行でも送らない (エラーにしない)。明細は行ごと全部の値が送られてくるので、
  触ったのか、ほかの人・NetSuite の再計算で変わったのかを見分けられない (変わっていた値をエラーにすると、触っていない利用者の保存が通らなくなる)
- **保存の途中失敗** (レビュー指摘 3): 本体はコネクターのデータソースを一括の追加にせず 1 件ずつ足す。保存が途中で失敗したら、本体が NetSuite に書き込み済みのレコード (`ChangedRecord`: モジュール・Id・種類) を
  保存の結果の `ModuleSubmitResult.UnrevertedRecords` に載せる (クライアントには送らない)。Example の `ExceptionHandlerUtils` が利用者向けの文言に「次のレコードは NetSuite に書き込み済みです (取り消されません): …」を書き添え、
  本番では NetSuite の失敗を Kind ごとの日本語の定型文 + リクエスト Id にする。書き込みへの 503 は `ServiceUnavailable` のままにし、Example の文言で「保存されていないことを確かめてから」と書く
  (処理が始まっていないと言い切れる資料が無い)
- **アプリのログインに NetSuite のアカウントを使うのは、コネクターの `NetSuiteLoginProvider` (`.Server`。2026-11-30 オーナー指示で汎用 OIDC から切り替え)。**
  Extras の Entra / Google と同じ外部ログインの口 (`IExternalLoginProvider`) の NetSuite 版で、コントローラーは持たない。ホストは対応表 (ExternalLoginTable) に 1 行と設定 `NetSuiteLogin` (ClientId / ClientSecret / ServiceUrl)。
  `.Server` はこのために Extras.Server に依存する。本人は ID トークンの `sub` (実物で「ロールの ID;従業員の internal ID」) の従業員の internal ID = ユーザー名。
  メールは突き合わせに使わない (実物は `email_verified` が false。汎用 OIDC は未検証のメールを断る)。同じ人が別のロールで入っても同じユーザー。
  方式 1 = ユーザーモジュールは DB のまま、従業員の internal ID を契約の `ExternalLoginName` の列と突き合わせる。方式 2 = ユーザーモジュールを NetSuite の `employee` にする (`ExternalLoginName` = Id、`LoginName` = メール。パスワード・有効フラグなし)。
  セッションの失効は使えない (Extras の `LoginAccountStore` はコネクターのデータソースでは行の読み出しだけに対応し、契約に DbColumnSessionStamp があると例外)。方式 2 はホストが `LoginAccountStore` に NetSuiteConnector を渡した `DbAccessor` を渡す必要がある。
  Example は `DataService.DbAccess` (コネクターを渡したもの 1 つ) を `ModuleDataIO`・`LoginAccountStore`・`PasswordLogin`・Extras の機能・一時ファイルに渡す (2026-11-20。このときは Extras を変えなかったが、その後 Extras の `LoginAccountStore` をコネクターのデータソースに対応させた (行の読み出しだけ・書き込みとセッションの失効は理由つきの例外))

- **取引の添付ファイル (2026-11-20 オーナー方針)**: 標準の REST だけ。外すは `!detach` だけで、File Cabinet のファイルを消さない・差し替えない。親の削除でもファイルに何もしない。
  一覧は利用者が NetSuite に作った保存検索を最後のページまで実行してサーバーで絞る (一覧の 1 ページで 1 回・キャッシュなし)。保存検索が無ければ足すだけ。
  読み直さない保存の後は名前だけにして、一覧を通らないダウンロードの道を作らない。ダウンロードは保存検索にその親とそのファイルの行があるときだけ。
  クライアントの ID・大きさは信じない (外す ID は保存検索と突き合わせる・大きさはサーバーで base64 から決める)。途中の失敗はやり直さず、孤立したファイルを自動で消さない
- **添付の列は取引だけ** (2026-11-20): 保存検索は接続に 1 つで、取引の internal ID は取引の種類をまたいで重ならないので、結果の親の ID だけで取引を決められる。取引でないレコードは ID が種類ごとに振られるので混ざる
- **保存検索の列の名前は接続文字列に書かせる** (2026-11-20): REST の結果で結合した列 (File の列) がどの名前で返るかの資料が無い。親の列だけ資料の例 (`internalid`) を既定にし、ファイルの ID と名前は必須
- **保存検索に無いファイルの ID を外す指定は黙って無視する** (2026-11-20): 別の画面で外された・ほかのレコードのファイル。保存の失敗にしない

## 守ること

- 本体は core のリポで変える (このリポから直接編集しない)。足りない口は本体の担当に相談
- ホスト (Starter) に置くべきもの (Controller・DI の要求) をライブラリに持ち込まない。組み込みは `DbAccessor` の `Connectors` にコネクターを渡す 1 行
- 実アカウントで確かめていないことを「確認済み」と書かない
- 公開リポジトリ。秘密鍵・Client ID・アカウント ID などの実物をコード・テスト・ドキュメントに書かない (テストの鍵はテストの中で生成する)
- 検証に使う NetSuite の環境の実データ (顧客・仕入先・取引の名前や ID・カスタム項目の ID や名前・件数などの環境の特徴) を、コード・テスト・モックのデータ・コメント・文書・会話に出さない。値はプログラムの中で比べて、出すのは合否と件数だけ。実データを読むプログラムはリポの外に置く
- 検証用の環境ではレコードを削除しない (作成と更新だけ。削除の確認は環境の持ち主の了承を得て、そのために作った行だけ)。メール・通知が送られる操作 (顧客あての送信・承認など) をしない
- 同じ作りのコネクター (Pleasanter・kintone・FileMaker・M365) と同じ修正を横並びで入れてきた。添付の補助と、結合・exists・集計をメモリで行う部品は各コネクターが写しで持っている (共通化は先送り)。どれかで直した不具合は、ほかのコネクターにも無いかを見る

## リリース

- パッケージは 3 つで、版は各 csproj の `<Version>` (いま `.Server` 0.2.2・無印 / `.Designer` 0.2.1。0.2.1 までは公開済み)。変わったパッケージだけ上げる。`.Designer` は `.Server` と無印を ProjectReference で参照するので、パッケージの依存はその版になる (依存先の版が公開されていること)
- `PackageReleaseNotes` は英語で、その版の変更だけに書き換える (前の版の文を残さない)
- `GeneratePackageOnBuild` なので Release でビルドすると `bin/Release` に nupkg ができる (`.Designer` は VS の MSBuild)。公開は nuget.org へ push する
- 公開済みの版の番号で作り直さない (nuget.org に同じ版は上げ直せない。直したら次の版)
- 本体 (`Codeer.LowCode.Blazor`) の版を上げるときは、全部の csproj (Example を含む) の参照をそろえて `NetSuiteConnectorTest` を流す

## 実物で確かめたこと (2026-11-27〜12-05。検証用の環境 1 つ)

読み出しと、取引でないレコードの作成・更新 (2026-11-27)、受注の作成と明細の数量の更新 (2026-11-30) を実物で確かめた。確かめた環境は 1 つだけなので、ほかの環境 (言語・時刻帯・通貨・子会社の構成が違うもの) で同じとは限らない。
実物を相手にした確認は、リポの外のプログラム (実データを読むため公開しない) で本体の `ModuleDataIO` を通して行い、合否だけを見た。リポに実物相手の自動テストは無い。
実物につなぐ環境 (NetSuite 側の設定・Example とデザイナの接続・確かめる順) の作り方は `Docs/TestEnvironment.md`。

前提どおりだったもの:
- 認証 (JWT の `scope` は配列で通る)・メタ情報の更新
- SuiteQL の結果 (キーは小文字・null の列は省かれる・真偽は T / F)。別名も小文字で返る (コネクターは大文字小文字を区別せずに受ける)
- 派生表での結合・ページング・集計、`ADD_MONTHS`、`TRUNC`、`LIKE ? escape '\'`
- REST の明細の `line` = `transactionline.id`。`mainline = 'F' and taxline = 'F'` で品目の行だけになる (受注・請求書・見積・商談・受領)。`uniquekey` は一意
- REST の形 (参照は `{id, refName}`・日時は `Z` つきで秒は無い・日付は `yyyy-MM-dd`)、メタデータの明細はその場の形で `line` を持つ・選択は `{id (enum), refName}`・複数選択は `{items: [...]}`
- 取引の種別の値 (確かめた種別について)

前提と違っていて直したもの (上の「SuiteQL への読み替え」に書いた): 日時の時刻帯・`NUMTODSINTERVAL`・明細とヘッダの符号・`select *` / `tl.*` の派生表・ヘッダの部門と場所・集計の項目での並び。
直した後、既存の受注で「詳細 (親の明細の列) = 一覧 (明細の表) = 集計」の数量・金額・税の一致、ヘッダの子会社・場所・部門・合計・税と REST の一致、日時が REST と同じ時点で読めること・日時の条件の境界を確かめた。

分かったが対応していないもの:
- **REST の項目名の小文字 = SuiteQL の列名、が成り立たない項目が多い** (取引のヘッダ・顧客・従業員など)。その項目をモジュールに置くと一覧が 400 / 500 になり、NetSuite はどの列かを言わないことがある。
  → 2026-12-08 から、メタ情報の更新のときに全部の項目を SuiteQL で確かめて、無い項目は REST で読む列にする (上の「メタ情報のファイル」。それまでは時間が増えるので調べていなかったが、
  カスタム項目にも標準の項目にも無い列が多く、置いてから実行時に分かるのでは使えないので調べることにした)。
  読み出しの文が 400 / 500 で断られたときに、その文が使う列を 1 つずつ読んで無い列を名指しする処理 (`NetSuiteConnector.FindUnknownColumnsAsync`) は、印の無い前のファイル・更新の後に NetSuite で変わった項目のために残している
- **ワークフローでロックされた取引は REST の GET が 400 になる** (expand の有無・fields の指定によらない)。
  → 明細の列を読むときに GET が 400 なら、明細の行を SuiteQL の `transactionline` から読んで REST と同じ形にする (`ReadLinesBySuiteQlAsync`。明細の表にしている明細だけ。値の読み替えは明細の表と同じ・参照の表示名は `BUILTIN.DF`)。
  行の項目のうち `transactionline` に列が無いものは入らない (REST で読める取引より項目が少ない)。無い列は最初の 1 回に調べて接続が覚える (項目が多いと最初の 1 件に数十秒かかる)。
  ロックされた取引の保存は NetSuite が断る (今の明細を REST で読めないので、そのエラーになる)
  その明細を SuiteQL から読む文 (`ReadLinesBySuiteQlAsync`) は、明細の表の項目の `IsInSuiteQl` (メタ情報の更新で transactionline に確かめた印) が false の項目を始めから外す (2026-12-14。行の項目の定義 `SublistFields` には印が無いので、同じ親・同じ明細の明細の表を引く)。
  前は印を見ずに全部の項目を並べ、断られてから項目を 1 つずつ調べていた (`ProbeColumnsAsync`。項目が百数十あると、プロセスを起動して最初の 1 回だけ 20 秒台)。調べて覚える経路 (`UnknownLineColumns`) は、印の無い古いメタ情報・更新の後に無くなった列のために残している
- メタデータに項目の `readOnly` が出ない (読み取り専用の判定は 0 件になる)。顧客では、NetSuite が決める項目 (番号・作成日時・更新日時) を読んだ値のまま更新に入れても保存は通り、値は変わらなかった
- % の項目 (税率など) は SuiteQL と REST で値が違う (桁の違いと見ているが確かめていない)
- まだ確かめていないもの: ヘッダの class、発注の場所、仕入請求・仕入先クレジットの部門、明細の表にしていない取引の符号
- Id のほかに条件が付いた書き込みの前の確認 (日時の条件) は、単体テストだけ。実物では確かめていない
- 明細の行を足す・消す (`replace`)・`line` だけの要素で行が残るか、添付は実物でまだ確かめていない

カスタム項目・カスタムレコード (2026-12-08。メタ情報 → 読み出し → 書き込みと元へ戻す):
- メタ情報: カスタムレコードはレコード種別として、カスタム項目 (レコード・取引のヘッダ・取引の明細・品目・カスタムレコードの項目) は標準の項目と同じ形で metadata-catalog に出る (コネクターは標準とカスタムを区別していない)
- SuiteQL に列が無い項目: カスタム項目では、値を保存しない設定の項目 (`customfield.isstored = 'F'`) がほぼ全部だった。標準の項目にも SuiteQL に無いものが少なからずあった (REST と名前が違う・REST だけにある)
- 長い文字のカスタム項目は、SuiteQL が上の「長い文字の項目」に書いた演算を断る。`=` と `like` はどちらも大文字・小文字を区別する
- 直した後 (項目を確かめて印を付ける・長い文字は `like`): 印は手で調べた結果と一致。カスタム項目のあるレコード (カスタムレコードを含む) を全部読めて、
  項目ごとの条件 (等しい・In・部分一致・空)・並び・集計が通った。等しいの条件の値が 10 万文字を超えると通らない (`like` のパターンが長すぎて 400。約 2 万文字は通る。対応しない)
- 書き込み (顧客・受注・カスタムレコード): 文字・整数・小数・真偽・日付・参照のカスタム項目を書いて、読み直して一致し、元の値へ戻せた
- **保存は成功と返るのに値が変わらない項目があった** (顧客と受注で数項目)。原因は確かめていない (スクリプト・ワークフローが保存のときに値を決める / 表示専用の項目、と見ている)。
  コネクターは検出しない (保存の後に読み直して比べると、NetSuite が値を整える項目で誤って失敗にし、書いた後のエラーになる)。メタデータにも印は無い
- 顧客のカスタム項目の 1 つは、メタデータにあるのに書くと「この項目はこのレコードに無い」(400) だった (フォーム・種別によって無い項目と見ている)

REST で読む列と、取引のヘッダの項目の SuiteQL での場所 (2026-12-08):
- SuiteQL に列が無い標準の項目を全部の取引で REST の値と突き合わせて、主の行にあるもの (部門・作成元)・`transaction` に別の名前であるもの (営業担当・受注と発注の状態・請求書の入金済みと残額) を対応表に足した。
  足した取引・項目は、メタ情報を更新すると SuiteQL の列に変わり (ほかの項目の印は変わらない)、その列での絞り込み・並べ替え・集計の件数と、REST の値との一致を確かめた
- 対応表に足さなかったもの: class (値の入った取引が無い)・消込済み (どの取引も同じ値)・見積と受注などの作成元 (主の行に値があるのに REST が返さない取引がある)・
  クレジットメモの入金済みと残額 (`transaction` の列が空)・請求先と出荷先の住所の選択 (`transaction` の住所の列とは別の値)・仕入請求などの部門 (値の入った取引が無い)
- REST で読む列: 顧客・仕入先・従業員・受注・請求書・発注・見積で、REST で読む列を全部並べて読めて、値の型が列の型と合った。要求は SuiteQL の 1 回 + 行ごとの 1 回

受注の作成・更新 (2026-11-30): 作った受注で、明細の数量を変える前と後に「詳細 (親の明細の列) = 一覧 (明細の表) = 集計 = REST」の一致と、作成日時・合計などを読んだ値のまま更新に入れても保存が通ることを確かめた。
このとき見つけた不具合 (同じ日時の列の `SYS_EXTRACT_UTC` が select と where の両方にあると 400) は直した (上の「SuiteQL への読み替え」の日時の列)。
受注は、アカウントのフォームの設定によって標準でない必須の項目が多いことがある (コネクターは本文に書かれた項目を送るだけ)。

本体 1.3.76 の結線 (`DbAccessor { Connectors }`) に載せ替えた後 (2026-12-02) に、読み出し (ページ送り・詳細・日時・集計) と顧客の更新・保存の途中失敗 (`UnrevertedRecords`) を流し直して成功した。
0.1.1 (2026-12-05) では読み出しだけを流し直した。顧客の削除 (確かめるために作った 1 件) も通った (2026-12-02)。作成・添付は流し直していない

アプリのログイン (2026-11-30。`NetSuiteLoginProvider`・方式 1):
- NetSuite で認証 (パスワード・MFA・同意) → `/signin-netsuite` → アプリのユーザー (AppUser の行) としてログインし、受注の一覧が開くまで通った
- ASP.NET Core の OpenID Connect の既定のままで通った: `response_mode=form_post`・トークンの要求 (secret を本文で送る。discovery は `client_secret_basic` / `none` しか書いていない)・
  `issuer` (`https://system.netsuite.com`。discovery の値と比べるので通る)・PS256 の署名・`at_hash`
- ID トークンのクレーム: `sub`・`email`・`email_verified` (false)・`aud`・`azp`・`scope`・`iss`・`exp`・`iat`・`nonce`・`jti`・`at_hash`。名前のクレームは無い。
  `sub` は「ロールの ID;従業員の internal ID」(後半が従業員の ID と一致することを確かめた。前半がロールの ID というのは値からの推定)
- データの読み書きはログインした人のトークンではなく、データソースの M2M の権限のまま (作りどおり)

## 未検証・未実装 (2026-11-13 時点。2026-11-27 に更新)

実物で確かめたのは上のものだけ。下の一覧のうち上に書いていないものは、いまも HTTP の偽物とモックだけで確かめている。
実際の応答・構文について裏が取れていない前提は `Docs/03_research_request.md` に質問として並べてある (回答が来たらコードの前提と突き合わせる)。特に不確かなもの:

- JWT の `scope` クレームの形 (配列で送っている)
- メタデータの JSON Schema での参照・選択肢・明細の書かれ方 (`NetSuiteRecordDefinition.GetKind` の判定)。
  固定の選択肢 = 文字の項目の `enum` / 選択の項目の `properties.id.enum`、読み取り専用 = `readOnly: true` は、Oracle のヘルプ (REST の metadata は JSON Schema / OpenAPI 3.0) と検索の要約から決めた。
  Oracle のブログ・コミュニティは読めなかった (403 / タイムアウト)。実物の metadata-catalog で書かれ方を確かめる。
  根拠にした資料 (Oracle NetSuite のヘルプ。`https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/` の下): メタデータ `chapter_1540810168.html`・OpenAPI 3.0 のメタデータ `section_1545126526.html`・
  明細とサブレコードの形 `section_1545141947.html`・選択と参照の形 `section_1545142037.html`・複数選択の形 `section_1545142093.html`・列挙の値の形 `section_1545142146.html`
- SuiteQL の結果の形 (null の省略・値が文字列・キーの大文字小文字) と、`TO_CHAR` した日時の時刻帯 (UTC として扱っている)
- REST の項目名の小文字 = SuiteQL の列名、が成り立つ範囲
- 集計で書く式 (`TRUNC` / `ADD_MONTHS`・派生表) を SuiteQL が受け付けるか
- 書き込みへの 5xx のうち、実行されていないと言えるもの (いまは 503 だけをそう扱っている)

明細と取引のレコードは、モック (NetSuite.Mock) を相手にしか確かめていない。実アカウントで裏が取れていないもの:

- メタデータでの明細の書かれ方 (その場の形か `$ref` か・…Collection / …Element の名前・行に `line` が載るか)
- `?replace=<明細>` の動き (送らなかった行が消える・残す行を `{"line":n}` だけで送ってよいか)
- `line` だけの要素で行が変わらずに残るか
- SuiteQL が `(select * from transaction where type = '...') 別名` の派生表を受け付けるか (結合・集計・ページングの中でも)
- 取引の種別の文字列 (`SalesOrd` など対応表の 41 種。2026-11-20 に足した 25 種は公開の記事の一覧から取った値で、REST のレコード名との対応も確かめていない)
- 明細の表にした取引 (`_lineSublists`) で、`transactionline` の mainline / taxline でない行が品目の明細の行だけになるか (請求書の請求可能な経費・時間の明細などが混ざらないか)
- 明細の `_readLines` の前提: `line` が行を消しても使い回されない・読んだ後に足された行は読んだときより大きい番号になる、とは仮定していない (並びの集まりで見る) が、`line` が行の同一性を保つことは前提
- `expandSubResources=true` の応答の形 (行の参照が `{id, refName}`・日時が `Z` つき)
- 明細の表: 行の REST の項目名の小文字 = `transactionline` の列名 (`item`・`quantity`・`expectedshipdate` など)
- 明細の表: `mainline = 'F' and taxline = 'F'` で対象の明細の行だけになるか (取引に明細が複数あるとき・送料や小計などの行が混ざらないか)
- 明細の表: `transactionline` の数量・金額の符号 (取引の種別によって REST と逆になる行があるという情報がある)
- 明細の表: `uniquekey` が行ごとに一意で、行を足し消ししても変わらないか (Id とページングの並びの最後に使っている)

未実装 (何が分かれば実装できるか):

- 複数選択: メタデータでの書かれ方 (`items` の配列か) と、REST で書く本文の形 (`{"items":[{"id"}]}` か) が実物で分かれば、列 (文字列の並び) と書き込みを決められる
- サブレコード (住所など): 公開の資料どうしで PATCH で直接変えられるかが食い違う。実物で「親の PATCH に入れ子で書けるか」「行の中のサブレコード (在庫の詳細) の形」が分かれば実装できる
- 取引でないレコードの明細をまたぐ検索・集計: SuiteQL でその明細を読む表の名前・親への結び付きの列・行のキーが分かれば、明細の表と同じ形で足せる
- 明細の表の対象を増やす (経費の明細・発注など): `transactionline` で品目の行と経費の行を分ける列 (`itemtype` など) が分かれば、`_lineSublists` に条件ごと足せる
- 取引の追加: 一覧に無い取引は、REST のレコード名と `transaction.type` の値の組が分かれば `_transactionTypes` に 1 行足す
- 固定の選択肢の表示名: メタデータに無い。SuiteQL で選択肢の表示名を読む表が分かれば取り込める (いまは Enum に人が書く)
- 対象外と決めたもの: 外部 ID の Upsert、保存検索 (添付の一覧に使う以外)・Dataset・Action・Transform、File Cabinet のファイルの削除・差し替え、取引でないレコードの添付

取引の添付ファイルはモックだけで確かめた (`AttachmentsTest`・`AttachmentsFieldTest`・Selenium の `SalesOrderAttachmentsTest`)。実物で確かめること (`Docs/07_netsuite_connector_addendum.md` の §7):

- F01 登録→添付→取得: 日本語名の PDF で、作成 204 と `x-ns-link`・添付 204・NetSuite の画面の添付・取得したバイト列のハッシュが一致するか
- F02 共有・解除・削除: 同じファイルを A と B に付けて A から外したとき A からだけ消えるか (コネクターは本体を消さない)
- F03 既存一覧・ページング: 保存検索の REST の結果が画面の添付と一致し、ほかの親のファイルが混ざらないか。`limit` / `offset` を `savedsearch/{id}/result` が受け付けるか・ページをまたいで欠け・重なりが無いか。
  結果の列の名前 (結合した File の列がどう返るか)・大きさの列の単位 (バイトか KB か)・種類の列の形
- F04 権限: 連携用のロールに要る権限 (File Cabinet・取引の編集・保存検索の実行)・scope は `rest_webservices` だけで足りるか。読めないフォルダのファイルのダウンロードが 403 になるか
- F05 サイズ: 10 MB 前後の境界 (multipart の分を含むか)・413 の形・リンクのファイル (`isLink`) が保存検索に出たときの中身の取得
- F06 障害からの再開: 登録の応答の消失・添付の拒否・添付の応答の消失で、`RecordId` / `UnattachedFileIds` と文言が照合に足りるか
- F07 環境別: 受注以外の取引 (商談など) で保存検索・添付・外すが同じに動くか

## レビュー (Docs/07) の対応状況

- 6 (メタ情報の更新): 対応済み。書く前に解釈し直して確かめる・置き換えは core の `WriteProjectServerFile` (書き終えてから置き換える)・同じファイルへの更新はプロセスの中で順に・読む側は中身 (配られたデザインは App.zip) の変化で読み直す
- 1 (明細の削除の推定): 対応済み (2026-11-20)。「決めてあること」の明細の同時編集。受入試験の 3 つ (A の数量変更と B の新規行が残る・B が消した行を A が変えても戻らない (Conflict)・明示した削除は指定の行だけ) をモックで確かめた (`MockSublistTest`)
- 2 (明細の表が同じ行の集まりになる): 対応済み (2026-11-20)。明細の表を、明細の種類が 1 つに決まる取引の `item` だけにした。Sandbox での照合 (REST の件数・金額と表の一覧・合計) は未実施
- 3 (部分成功と結果不明): 対応済み。書き込み済みのレコードは本体が保存の結果 (`UnrevertedRecords`) に載せ、Example が文言に書き添える・Example の本番の定型文。
  503 は ServiceUnavailable のまま (文言で照合を求める)。受入試験の Production 設定の Example での実行は未実施 (Selenium は開発設定)
- 4 (方式 2 の結線): 対応済み (2026-11-20)。Selenium の方式 2 の `[Ignore]` を外して成功
- 5 (Id 以外の条件): 文書で対応 (2026-11-20。Docs/NetSuite.md の保存・SpecDocs のやってはいけないこと)。挙動は従来どおり (先に読んで確かめてから Id で書く。`NetSuiteConnectorTest` の楽観ロックつきの更新のテスト)。
  承認と編集を並行したときの順序の確認は Sandbox 待ち
