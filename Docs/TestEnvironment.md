# テスト環境 (実物の NetSuite につないで確かめる環境) の作り方

検証用の NetSuite のアカウントに接続の設定を作り、Example のアプリとデザイナを実物につないで、未確認の項目を確かめられる状態にするまでの手順です。
このリポジトリには実物を相手にした自動テストがありません。前任者の環境・設定・記憶は使えない前提で、ゼロから作ります。

## Claude Code への進め方

- 上の手順から順に進めます。各手順の「確かめ方」が通ってから次の手順へ進みます
- NetSuite の画面の操作は担当者がします。メニューの場所やボタンの名前が分からないときは、担当者に「いま見えている画面の見出しと項目の名前」を聞きます。推測で設定を進めません
- 秘密 (Client ID・Client Secret・Certificate ID・アカウント ID・秘密鍵・接続文字列) は聞かない・表示しない・読まないでください。担当者が自分でファイルに書きます (下の「4. 接続情報の置き方」)
- NetSuite から読んだ値・エラーの本文・メタ情報のファイルの中身を会話に出しません。プログラムの中で比べ、出すのは合否と、確かめた件数 (比べた行の数など) だけです (下の「7. 守ること」)
- 手順の途中で NetSuite 側に作った設定は、その場で「作った設定の一覧」に足します (手順 0)

## 1. この環境でできるようになること

| できるようになること | 内容 |
|---|---|
| デザイナの実物接続 | Example のデザイナで Tools > NetSuite のメタ情報を更新 を実物に対して実行し、実物のレコードからモジュールを作る・デザインチェックを通す |
| Example のアプリの実物接続 | Example の Web アプリを実物につなぎ、一覧・検索・詳細・集計・保存と、NetSuite のアカウントでのログインを画面で試す |
| 未確認の項目の確認 | [TODO.md](TODO.md) の「1. 実物の NetSuite で確かめる」と [06_sandbox_verification_plan.md](06_sandbox_verification_plan.md)・[07_netsuite_connector_addendum.md](07_netsuite_connector_addendum.md) の §7 (F01〜F07) を、リポジトリの外に置いたプログラムと画面で確かめる |

この環境が無くても動くテストは、これまでどおり動きます。実物の確認と混ぜないでください。

| テスト | 相手 | 実物の環境 |
|---|---|---|
| `.Test` (単体) | HTTP の偽物 (`Harness/FakeNetSuite`) とモック (`NetSuite.Mock`) | 要りません |
| `.DesignerTest` (デザイナの GUI) | テストの中で立てるモック | 要りません |
| `.SeleniumTest` (ブラウザ) | テストの中で立てるモック | 要りません |
| モックで手で試す ([NetSuiteMock.md](NetSuiteMock.md)・[Example.md](Example.md)) | 手元で起動したモック | 要りません |

モックで通っても実物で通るとは限りません。実物で分かったことは、コードとモックの両方に入れます ([Handover.md](Handover.md) の「実物とモックは違う」)。

## 2. 要るもの

### NetSuite 側

| 要るもの | 内容 |
|---|---|
| 検証用のアカウント | Sandbox や開発用のアカウントなど、本番でないもの。入手できる種類は契約に依るので、担当者に確かめてもらいます。本番のアカウントは使いません |
| 管理者の権限 | 機能の有効化・インテグレーション・OAuth 2.0 Client Credentials (M2M) Setup・ロール・従業員へのロールの割り当て・(添付を確かめるなら) File Cabinet のフォルダと保存検索を作れる人。担当者自身か、作業を頼める人 |
| 有効にする機能 | REST Web Services・OAuth 2.0・SuiteAnalytics Workbook ([NetSuite.md](NetSuite.md) の「1. NetSuite 側の準備」) |
| 連携用の利用者 (従業員) | M2M の設定で選ぶ Entity。データの読み書きはこの従業員とロールの権限で行われます |
| ログインを試す利用者 (従業員) | NetSuite のアカウントでのログインを試すときだけ。担当者自身の利用者でもかまいません |

設定の手順の Oracle の資料 (調査資料 `01`・`05` が根拠にしたもの):

- Prerequisites and Setup for REST Web Services: https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/article_5085602973.html
- OAuth 2.0 Client Credentials Setup: https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/section_162686838198.html
- Set Up OAuth 2.0 Roles: https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/section_157771510070.html

### 手元

- [Handover.md](Handover.md) の「準備」と同じもの (Visual Studio 2022・.NET 8 SDK と .NET 10 SDK・CLB のライセンスを登録したマシン)
- `openssl` (Git for Windows の Git Bash に入っています)。鍵と証明書を作るのに使います
- ログインを試すなら、`dotnet dev-certs https --trust` 済みの開発用証明書 (アプリを https で起動するため)

### 担当者が先に決めること

手順 1 の前に、Claude Code は次を担当者に聞きます。答えは環境の持ち主の了承の範囲で決めてもらいます。

| 決めること | 決まらないと |
|---|---|
| 使うアカウントは本番でない検証用か。環境の持ち主は誰か (作った設定を伝える相手) | 始めません |
| 書き込み (作成・更新) をしてよいか。よいなら、どのレコード種別に何件まで作ってよいか (顧客・受注など) | 読み出しだけの最小のロールで進め、書き込みの確認はしません |
| 取引の作成で、顧客あてのメールや承認の通知が出る設定になっていないか | 取引の作成はしません |
| 添付ファイルを確かめてよいか (File Cabinet にフォルダを作る・テスト用のファイルを置く・保存検索を作る) | 添付の確認 (F01〜F07) はしません |
| NetSuite のアカウントでのログインを試してよいか (ログイン用のインテグレーションを作る) | 手順 8 を飛ばします |
| 検証の作業フォルダの場所 (リポジトリの外。以下 `<検証用フォルダ>`) | 始めません |

レコードの削除は、どの場合もしません (下の「7. 守ること」)。

## 3. 構築の手順

### 手順 0. 作業フォルダと「作った設定の一覧」

- **担当者に聞くこと**: `<検証用フォルダ>` の場所 (リポジトリの外。例 `C:\NetSuiteVerify`)。
- **担当者が画面でやること**: なし。
- **Claude Code がやること**:
  - 次のフォルダを作ります。
    ```
    <検証用フォルダ>\
      keys\        秘密鍵と証明書 (手順 3)
      Design\      Source/Example/Design の写し (手順 6)
      Designs\     デザインの配置先 (App.zip)
      Data\        ログインするユーザーの DB (SQLite)
      checks\      確かめるためのプログラム (5. 確かめる順)
    ```
  - `<検証用フォルダ>\作った設定.md` を作り、手順ごとに NetSuite に作った設定の**種類と付けた名前だけ** (例: 「インテグレーション: CLB NetSuite 検証用 M2M」) を足していきます。ID・Client ID・秘密は書きません。検証が終わったら、担当者がこの一覧を環境の持ち主に渡し、消すときの手がかりにします
  - リポジトリの `Source/Example/Design` は**実物につながない**でください。そこの `ServerFiles/netsuite.NetSuite.metadata.json` はモックから書き出したもので Git に入っており、単体テスト (`Example_Designのメタ情報のファイルはモックから書き出したものと同じ`) が一致を確かめています。実物でメタ情報を更新すると、実物の項目名 (カスタム項目を含む) で上書きされます
- **確かめ方**: フォルダがあり、`<検証用フォルダ>` がリポジトリの外にあること (`git -C <リポ> status` に出ない)。

### 手順 1. 機能を有効にする

- **担当者に聞くこと**: REST Web Services・OAuth 2.0・SuiteAnalytics Workbook が有効か (分からなければ、有効にする画面を開いてもらう)。
- **担当者が画面でやること**: 3 つの機能を有効にします。画面の場所は上の Oracle の資料 (Prerequisites and Setup for REST Web Services) に従ってもらいます。このリポジトリの資料では画面の場所を確かめていません。
- **Claude Code がやること**: 担当者が見ている画面の見出しと項目名を聞き、資料の機能名と突き合わせます。
- **確かめ方**: 担当者が、3 つの機能が有効になっている画面を見て「有効」と答えること。

### 手順 2. インテグレーションレコード (M2M 用)

- **担当者に聞くこと**: インテグレーションに付ける名前 (検証用と分かる名前)。
- **担当者が画面でやること**:
  - Setup > Integration > Manage Integrations から、新しいインテグレーションを作ります
  - Client Credentials (Machine to Machine) Grant を有効にし、Scope に REST Web Services を選びます ([NetSuite.md](NetSuite.md) の「1. NetSuite 側の準備」)
  - 保存した後に出る Client ID を、担当者だけが見られる場所に控えます (会話に貼りません)
- **Claude Code がやること**: 「作った設定の一覧」にインテグレーションの名前を足します。
- **確かめ方**: 担当者が、Manage Integrations の一覧にそのインテグレーションがあり、Client Credentials の Grant と REST Web Services の Scope が付いていると答えること。

### 手順 3. 鍵と証明書を作る

- **担当者に聞くこと**: なし (NetSuite が受け付ける鍵の長さ・証明書の有効期限の上限は、このリポジトリの資料で確かめられていません (`03` の Q-A4)。登録で断られたら、画面の文言を担当者に要約してもらいます)。
- **担当者が画面でやること**: なし。
- **Claude Code がやること**: Git Bash で、秘密鍵 (暗号化しない PEM) と自己署名の証明書を `<検証用フォルダ>\keys` に作ります。秘密鍵の中身は表示しません。
  ```bash
  openssl req -x509 -newkey rsa:4096 -sha256 -nodes -days 365 \
    -keyout "<検証用フォルダ>/keys/netsuite-m2m.key.pem" \
    -out "<検証用フォルダ>/keys/netsuite-m2m.cert.pem" \
    -subj "/CN=clb-netsuite-verify"
  ```
  - 署名方式は接続文字列の既定 `PS256` (RSA の鍵) のままにします。EC の鍵にするなら `Algorithm` を `ES256` などに合わせます
  - コネクターは暗号化した PEM を読めないので `-nodes` にします。そのぶん、フォルダは担当者のアカウントだけが読めるようにします (PowerShell の例: `icacls "<検証用フォルダ>\keys" /inheritance:r /grant:r "$($env:USERNAME):(OI)(CI)F"`)
- **確かめ方**:
  - `openssl x509 -in "<検証用フォルダ>/keys/netsuite-m2m.cert.pem" -noout -subject -enddate` が subject と期限を出す (公開側なので表示してよい)
  - 秘密鍵は、1 行目が `-----BEGIN PRIVATE KEY-----` かどうかだけを true / false で出す (中身は出さない)

### 手順 4. ロールを作る

- **担当者に聞くこと**: ロールに付ける名前。書き込み・添付・ログインの確認をするか (「担当者が先に決めること」の答え)。
- **担当者が画面でやること**: 管理者ロールを使わず、下の表の権限だけを持つロールを作ります ([NetSuite.md](NetSuite.md))。権限の画面での名前とレベルの呼び方は、担当者に画面で確かめてもらいます (このリポジトリの資料に名前があるものは英語の名前を書いています)。

  読み出しだけの最小:

  | 権限 | 要る理由 | 根拠 |
  |---|---|---|
  | REST Web Services | REST (メタ情報・レコード) と SuiteQL の呼び出し | NetSuite.md |
  | Log in using OAuth 2.0 Access Tokens | M2M のトークンで呼び出す | NetSuite.md |
  | SuiteAnalytics Workbook | SuiteQL (一覧・件数・集計・明細の表) | NetSuite.md・`05` |
  | 扱うレコードの閲覧: 顧客・子会社・品目・受注・従業員 | Example のモジュール (`Customer`・`Subsidiary`・`Item`・`SalesOrder` / `SalesOrderLine`・`Employee`) が読む | NetSuite.md・Example のデザイン |

  書き込みを確かめるときに足すもの:

  | 権限 | 要る理由 |
  |---|---|
  | 顧客の作成・編集 | 顧客の作成・更新 |
  | 受注の作成・編集 | 受注の作成と明細の更新 (行を足す・消すを含む) |

  削除を含むレベルは付けません。誤って削除の操作をしても NetSuite が断ります (権限不足は `PermissionDenied`)。

  添付ファイルを確かめるときに足すもの ([NetSuite.md](NetSuite.md) の「取引の添付ファイル」の「NetSuite 側の準備」の 4):

  | 権限 | 要る理由 |
  |---|---|
  | File Cabinet (Documents and Files) の作成・参照 | ファイルの登録・ダウンロード |
  | 取引の編集 | 添付する・外す (`!attach` / `!detach`) |
  | 保存検索の実行 (保存検索を公開するか、ロールに使わせる) | 付いているファイルの一覧 |

  scope は `rest_webservices` のままで足りるか、ほかに要る権限があるかは実物で未確認です (F04)。

  必要なときだけ:

  | 権限 | 要る理由 |
  |---|---|
  | System Notes for Analytics and REST | `06` の T-L03 (System Notes を SuiteQL で読む) をするときだけ (`05` の L3) |

- **Claude Code がやること**: 表を担当者に見せ、付けた権限を項目ごとに「付けた / 付けない」で答えてもらいます。「作った設定の一覧」にロールの名前を足します。
- **確かめ方**: 担当者が、ロールの権限の画面で上の表の権限が付いている (削除を含むレベルが無い) と答えること。実際に足りているかは手順 6 のメタ情報の更新で分かります。

### 手順 5. 連携用の利用者にロールを割り当て、証明書を登録する (OAuth 2.0 Client Credentials)

- **担当者に聞くこと**: 連携用の利用者 (従業員) を新しく作るか、既にある検証用の従業員を使うか。新しく作れるか (ライセンスの扱いを含めて) は環境の持ち主に確かめてもらいます。
- **担当者が画面でやること**:
  - 連携用の従業員に手順 4 のロールを割り当てます (従業員のレコードでのロールの割り当ての場所は、担当者に画面で確かめてもらいます)
  - OAuth 2.0 Client Credentials (M2M) Setup の画面で、新しい組を作ります。インテグレーション (手順 2)・Entity (連携用の従業員)・ロール (手順 4) を選び、証明書 `<検証用フォルダ>\keys\netsuite-m2m.cert.pem` (公開側) を登録します。画面の場所は上の Oracle の資料 (OAuth 2.0 Client Credentials Setup) に従ってもらいます
  - 出た Certificate ID を控えます (会話に貼りません)
  - 秘密鍵 (`netsuite-m2m.key.pem`) は NetSuite に登録しません
- **Claude Code がやること**: 登録するのは `.cert.pem` のほうだと念を押します。「作った設定の一覧」に、M2M の組 (インテグレーション・従業員・ロールの名前) と従業員を新しく作ったかを足します。
- **確かめ方**: 担当者が、M2M Setup の一覧にその組があると答えること。トークンが取れるかは手順 6 で確かめます。

### 手順 6. デザイナを実物につなぎ、メタ情報を更新する

- **担当者に聞くこと**: 接続文字列のファイルを書き終えたか。
- **担当者が画面でやること**: `designer.settings.Development.json` の `<...>` を自分で埋めます (下の「4. 接続情報の置き方」)。デザイナでメタ情報の更新を実行し、進み具合の画面を見ます。
- **Claude Code がやること**:
  1. Example のデザイナをビルドします (リポのルートで。WPF なので VS の MSBuild。MSBuild のパスは [CLAUDE.md](../CLAUDE.md) の「GUI テスト」と同じ)。
     ```bash
     MSBUILDDISABLENODEREUSE=1 "C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" Source/Example/LowCodeApp.Designer/LowCodeApp.Designer.csproj -restore -m:1 -v:m
     ```
  2. デザインのプロジェクトを写します。モック用の設定とモックのメタ情報は写しません (写しを「メタ情報がまだ無い」状態から始めるため)。
     ```powershell
     robocopy <リポ>\Source\Example\Design <検証用フォルダ>\Design /E /XF designer.settings.Development.json netsuite.NetSuite.metadata.json
     ```
  3. `<検証用フォルダ>\Design\designer.settings.Development.json` のひな形を作ります (「4. 接続情報の置き方」。フォルダのパスは Claude Code が書き、秘密の 3 つは `<...>` のまま)。書いたら担当者に埋めてもらい、その後このファイルは読みません
  4. ログインするユーザーの DB を作ります ([Example.md](Example.md) の 3)。
     ```powershell
     <リポ>\Source\Example\LowCodeApp.Designer\bin\Debug\net8.0-windows\LowCodeApp.Designer.exe sql <検証用フォルダ>\Design --datasource Main --file <リポ>\Source\Example\Data\main.sql --out <検証用フォルダ>\sql-result.json
     ```
  5. デザイナを写しのプロジェクトで起動します: `LowCodeApp.Designer.exe <検証用フォルダ>\Design\app.clprj`。担当者に Tools > NetSuite のメタ情報を更新 を実行してもらいます (10 分ほどかかります)
  6. 更新が終わったら、`<検証用フォルダ>\Design\ServerFiles\netsuite.NetSuite.metadata.json` に Example が使う表 (`customer`・`subsidiary`・`item`・`salesorder`・`salesorder_item`・`employee`) があるかを、プログラムで表ごとに yes / no だけ出します (ファイルの中身・表の数は出しません)
- **確かめ方**:
  - 進み具合の画面に、レコード種別の数が出て読み進む = トークンの取得とレコード種別の一覧 (`GET record/v1/metadata-catalog`) が通った
  - 更新がエラーなく終わり、上の表が yes = その表で SuiteQL が通った (取引でないレコードは `select id from <表>` を 1 件で試して読めたものだけがファイルに入るため。取引は SuiteQL の対応表で入ります)
  - デザインチェックで、NetSuite のメタ情報の案内 (「メタ情報がありません」) が出ない
  - 写しのデザインチェックに `CustomRecordSample` の「テーブル … が存在しません」が出るのは、そのカスタムレコード (`customrecord_sample`) がモックにしか無いためです。写しからそのモジュールを外すか、指摘を無視します
  - Example のモジュールはモックに合わせて作ったものなので、実物に無い列の指摘が出ることがあります。担当者に指摘を読んでもらい、写しのモジュールから外します (標準の項目名だけを会話に出してもらいます)

### 手順 7. Example のアプリを実物につなぐ

- **担当者に聞くこと**: 起動用のスクリプトの `<...>` を埋め終えたか。
- **担当者が画面でやること**:
  - デザイナで写しのプロジェクトをデプロイします (配置先は `<検証用フォルダ>\Designs`。`designer.settings.Development.json` の `DeployInfo`)
  - 自分のターミナルで起動用のスクリプトを実行し、アプリを起動します (アプリのログに実データが出ることがあるので、担当者の画面で動かします)
  - ブラウザで `http://localhost:5085` (ログインを試すときは `https://localhost:7137`) を開き、admin / admin でログインして「顧客」の一覧を開きます
- **Claude Code がやること**: 起動用のスクリプト `<検証用フォルダ>\start-app.ps1` のひな形を作ります (「4. 接続情報の置き方」)。ログインの設定の行は手順 8 まで注釈にしておきます。
- **確かめ方**:
  - 担当者が、「顧客」の一覧がエラーなく開く (行があれば出る) と答えること
  - 「受注」の一覧と詳細 (明細の行)、「受注明細」の一覧も開くこと (最初のページに時間がかかることがあります。[TODO.md](TODO.md) の「4. 速さ」)
  - 一覧が開かない・エラーになるときは「6. つまずく所」

書き込みをしてよいと決めた場合だけ、続けて次を試します (作ったレコードは消しません)。

- 顧客を 1 件作って保存し、項目を 1 つ変えて保存する。担当者が、詳細を開き直して値が変わったことを見る
- 受注の作成は、取引の作成でメール・通知が出ない設定だと担当者が確かめてから。Example の受注のモジュールには送信しない指定の項目がありません。要るなら、写しの受注のモジュールに送信しない指定の項目 ([Handover.md](Handover.md) の「守ること」の `toBeEmailed` など。実物のメタ情報にあるかを手順 6 のようにプログラムで yes / no で確かめる) を足し、値を false にします

### 手順 8. NetSuite のアカウントでログインする (方式 1)

- **担当者に聞くこと**: ログインを試す利用者 (従業員) をどれにするか。その利用者のロールに Log in using OAuth 2.0 Access Tokens を付けてよいか。
- **担当者が画面でやること** ([NetSuite.md](NetSuite.md) の「NetSuite のアカウントでログインする」):
  - M2M とは別に、ログイン用のインテグレーションを作ります (分けておくと、後で片方だけ消せます)。Authorization Code Grant を有効にし、Scope に `openid` と `email` を選び、Redirect URI に `https://localhost:7137/signin-netsuite` を書きます。`localhost` の URI を受け付けるかは画面で確かめてもらいます。Client ID と Client Secret を控えます (会話に貼りません)
  - ログインする利用者のロールに Log in using OAuth 2.0 Access Tokens を付けます
  - 起動用のスクリプトのログインの 3 行 (`NetSuiteLogin__ClientId` / `NetSuiteLogin__ClientSecret` / `NetSuiteLogin__ServiceUrl`) の注釈を外して埋め、アプリを `https` のプロファイルで起動し直します
  - アプリに admin でログインし、メニューの「ユーザー」で、ログインする人の行の NetSuite従業員ID に、その従業員の internal ID を入れます (自分で入力。会話には出しません)。`main.sql` が入れるモックの従業員の行 (佐藤 一郎・ID `1`) は、実物の別の従業員と一致しうるので、その行の NetSuite従業員ID を空にします (この DB は手元の SQLite で、NetSuite のレコードではありません)
  - アプリからログアウトし、ログイン画面の「NetSuite」のボタンでログインします
- **Claude Code がやること**: 「作った設定の一覧」に、ログイン用のインテグレーションと、権限を足したロールを足します。
- **確かめ方**: 担当者が、NetSuite での認証の後にアプリへ戻り、NetSuite従業員ID を入れた行のユーザーとしてログインした状態で「受注」の一覧が開くと答えること。行の無い利用者では「このアカウントは登録されていません」でログイン画面に戻ります。

ログインの方式 2 (ユーザーモジュールを NetSuite の `employee` にする) は、[Example.md](Example.md) のとおり写しの `app.clprj` の `CurrentUserModuleDesignName` を `Employee` にして配り直します。方式 2 では admin / admin のパスワードのログインが使えなくなるので、方式 1 を確かめた後にします。

## 4. 接続情報の置き方

秘密 (Client ID・Client Secret・Certificate ID・アカウント ID の入った URL・秘密鍵) は、担当者がエディタで自分で書きます。Claude Code は値を聞かず、表示せず、書いた後のファイルを読みません。
書けたかを確かめるときは、担当者がよいと言った場合だけ、プログラムでキーの名前があるか・`<` が残っていないかを true / false で出します (値は出しません)。

| もの | 置き場 | Git |
|---|---|---|
| 秘密鍵 | `<検証用フォルダ>\keys\netsuite-m2m.key.pem` | リポジトリの外 |
| 証明書 (公開側) | `<検証用フォルダ>\keys\netsuite-m2m.cert.pem` | リポジトリの外 |
| デザイナの接続文字列 | `<検証用フォルダ>\Design\designer.settings.Development.json` | リポジトリの外 (リポジトリの同じ名前のファイルも `.gitignore` 済み) |
| アプリの接続文字列・ログインの設定 | `<検証用フォルダ>\start-app.ps1` の中の環境変数 | リポジトリの外 |
| 実物のメタ情報 | `<検証用フォルダ>\Design\ServerFiles\netsuite.NetSuite.metadata.json` | リポジトリの外 (環境の項目名が入るので、リポジトリに入れない) |

接続文字列のキー ([NetSuite.md](NetSuite.md) の「2. データソース」。読み取りは `NetSuiteConnectionSettings`):

| キー | 必須 | 書く値 |
|---|---|---|
| `Provider` | ○ | `NetSuite` |
| `ServiceUrl` | ○ | アカウント固有の SuiteTalk の URL (Setup > Company > Company Information > Company URLs で確かめる)。https だけ。リダイレクトには従いません |
| `ClientId` | ○ | 手順 2 の Client ID |
| `CertificateId` | ○ | 手順 5 の Certificate ID (JWT の `kid`) |
| `PrivateKeyPath` | ○ | 秘密鍵のパス (`PrivateKey` に本文を書く方法もありますが、検証ではファイルにします) |
| `Algorithm` | | 既定 `PS256` |
| `Scope` | | 既定 `rest_webservices` (手順 2 の Scope) |
| `AttachmentFolderId`・`AttachmentSavedSearchId`・`AttachmentSearch...Column` | | 添付を確かめるときだけ ([NetSuite.md](NetSuite.md) の「取引の添付ファイル」) |

デザイナ (`<検証用フォルダ>\Design\designer.settings.Development.json`):

```json
{
  "ConnectionStrings": {
    "Main": "Data Source=<検証用フォルダ>/Data/verify.db;",
    "NetSuite": "Provider=NetSuite;ServiceUrl=https://<アカウント ID>.suitetalk.api.netsuite.com;ClientId=<Client ID>;CertificateId=<Certificate ID>;PrivateKeyPath=<検証用フォルダ>\\keys\\netsuite-m2m.key.pem"
  },
  "CurrentDeployInfoName": "verify",
  "DeployInfo": {
    "verify": {
      "DeployMethod": "FileSystem",
      "AppName": "App",
      "Directory": "<検証用フォルダ>\\Designs"
    }
  }
}
```

アプリ (`<検証用フォルダ>\start-app.ps1`。環境変数はこのスクリプトのプロセスの中だけに置き、ユーザーやマシンの環境変数にはしません。モックで動かすときに実物の設定が混ざらないようにするためです):

```powershell
$env:ConnectionStrings__NetSuite = "Provider=NetSuite;ServiceUrl=https://<アカウント ID>.suitetalk.api.netsuite.com;ClientId=<Client ID>;CertificateId=<Certificate ID>;PrivateKeyPath=<検証用フォルダ>\keys\netsuite-m2m.key.pem"
$env:ConnectionStrings__Main = "Data Source=<検証用フォルダ>\Data\verify.db;"
$env:DesignFileDirectory = "<検証用フォルダ>\Designs"
# 手順 8 で注釈を外す (ClientId が空ならログインのボタンは出ない)
# $env:NetSuiteLogin__ClientId = "<ログイン用のインテグレーションの Client ID>"
# $env:NetSuiteLogin__ClientSecret = "<ログイン用のインテグレーションの Client Secret>"
# $env:NetSuiteLogin__ServiceUrl = "https://<アカウント ID>.suitetalk.api.netsuite.com"
dotnet run --project <リポ>\Source\Example\LowCodeApp.Server --launch-profile https
```

- Example のアプリは `ConnectionStrings:<データソース名>` を接続文字列にします (`Program.cs`)。`appsettings.Development.json` の `Main`・`DesignFileDirectory` は上の環境変数で上書きします
- Production 設定で確かめるとき (TODO の「Production 設定の Example」) は `ASPNETCORE_ENVIRONMENT` を `Production` にします。`appsettings.Development.json` が読まれなくなるので、要る設定 (`FileSystemStorages` など) も環境変数で渡します
- 担当者が望めば、Claude Code が `<検証用フォルダ>\keys`・`designer.settings.Development.json`・`start-app.ps1` を読まないように、`.claude/settings.local.json` (Git に入りません) の permissions の deny に足してもらいます

## 5. 確かめる順

[Handover.md](Handover.md) の「次にやること」と [TODO.md](TODO.md) の「1. 実物の NetSuite で確かめる」の順に進めます。

1. **明細の行を足す・消す (`replace`)**: 確かめるために作った受注で、行を足す → 行を消す → `line` だけの要素で残した行が変わらないか。各段階で「詳細 (親の明細の列) = 一覧 (明細の表 `salesorder_item`) = 集計」の数量・金額が一致するか (`06` の T-K02・T-K03・T-K05)
2. **取引の添付ファイル** (`07` §7。F01 と F03 を先に): 先に保存検索の REST (`query/v1/savedsearch/{id}/result`) が `limit` / `offset` のページ送りを受け付けるかを見ます。ファイルを置くフォルダと保存検索を作り ([NetSuite.md](NetSuite.md) の「取引の添付ファイル」の「NetSuite 側の準備」)、結果の列の名前を確かめて接続文字列の `AttachmentSearch...Column` に担当者が書きます。F02 の「テスト用本体を削除」は、環境の持ち主の了承が無ければしません
3. **受注の一覧が遅い原因** (最初のページに 50 秒ほどかかった。原因は未調査)
4. **まだ確かめていない列**: ヘッダの class (値の入った取引が無い)・発注の場所・仕入請求と仕入先クレジットと支払の部門 (値の入った取引が無い)・消込済み (cleared。どの取引も同じ値で、主の行と一致しても確かめたことにならない)・見積と受注の作成元 (主の行に値があるのに REST が返さない)・クレジットメモの入金済みと残額 (`foreignamountpaid` / `foreignamountunpaid` が空)・明細の表にしていない取引の符号・発注のヘッダの合計の符号
5. **対応していないもの**: 読み取り専用の判定 (メタデータに `readOnly` が出ない)・% の項目
6. **Id のほかに条件が付いた書き込みの前の確認** (日時の条件)
7. **ログインの方式 2**
8. **Production 設定の Example での、保存が途中で失敗したときの文言** (レビュー指摘 3 の受入試験)
9. `06` のうち、コネクターが使っている機能に当たるもの (T-M03 のロールによる行・列の制限、T-L01 の System Notes の記録主体など)。T-C01 はコードの側の確認で、実物は要りません。対象外と決めた機能 ([CLAUDE.md](../CLAUDE.md) の「未実装」の「対象外と決めたもの」: Action・Transform・保存検索 (添付以外)・Dataset など) の項目は飛ばします

確かめるときの決まり:

- 確かめるプログラムは `<検証用フォルダ>\checks` に置きます (実データを読むのでリポジトリに入れません)。組み方は単体テストの `Test/Harness/MockHarness.cs` (本物のコネクター + 本体の `ModuleDataIO`) を手本にし、接続先を実物にします。接続文字列はプログラムがファイルか環境変数から読み、表示しません
- 値はプログラムの中で比べ、出すのは合否と、確かめた件数 (比べた行の数・一致した数) だけです。顧客の総数・レコード種別の数などの環境の数は出しません
- 失敗は `NetSuiteException` の `Kind`・HTTP の状態・`ErrorCode` だけを出します。メッセージの本文には項目名・レコードの種別が入るので出さず、要るときは担当者に見てもらい、標準の項目名かを確かめてから要点だけを聞きます
- 書き込みは、担当者が決めた範囲のレコード種別と件数だけ。作ったレコードの Id はプログラムが `<検証用フォルダ>` のファイルに書き、会話には出しません
- `06` の証跡 (要求・応答の保存) を取るときは、担当者が `<検証用フォルダ>` に置きます。Claude Code は中身を会話に出しません
- 分かったことは、環境の特徴を入れずに [CLAUDE.md](../CLAUDE.md) の「実物で確かめたこと」・[TODO.md](TODO.md)・モック (`NetSuite.Mock`) に反映します。実物で確かめていないことを「確認済み」と書きません

## 6. つまずく所

リポジトリの文書とコードから分かっているものです。

| 見え方 | 原因と対処 |
|---|---|
| メタ情報の更新・アプリが `Authentication` ("NetSuite authentication failed.") | 鍵・証明書・Client ID・M2M の設定のどれか。登録したのが公開側の証明書か、Certificate ID と鍵の組が合っているか、M2M の組のインテグレーションが接続文字列の Client ID のものか、`Algorithm` が鍵の種類 (RSA = PS、EC = ES) に合っているかを見ます |
| "the private key could not be used with PS256" | 鍵のファイルが読めない形 (暗号化した PEM など) か、署名方式と鍵の種類が合わない |
| リダイレクト (3xx) の `InvalidRequest` | `ServiceUrl` がアカウントの SuiteTalk の URL ではない (Company URLs の値をそのまま書く) |
| 接続文字列の誤り | デザイナはプロジェクトを開けますが「データベース '…' へ接続できません。」のトーストと、デザインチェックの「接続文字列に誤りがあります: <理由>」が出ます。理由は誤っている項目と書き方で、秘密は出ません |
| メタ情報に表が入らない (デザインチェックの「テーブル … が存在しません」) | ロールにそのレコードの権限が無いと、メタ情報の更新はエラーにせずそのレコードを飛ばします (400 / 403 / 404)。手順 4 の権限を見直し、更新し直します。対応表に無い取引も入りません |
| `PermissionDenied` | ロールの権限不足。ロールの制限で行が返らないこともあるので、0 件が権限によるものかは `06` の T-M03 の形で確かめます |
| 一覧が 400 / 500 になる・無い列を名指しする `NotSupported` | REST の項目名の小文字が SuiteQL の列名と違う項目がある (取引のヘッダ・顧客・従業員など)。その項目をモジュールから外します |
| 受注の作成が `InvalidRequest` (`ErrorCode` / `ErrorPath` つき) | アカウントのフォームの設定で、標準でない必須の項目が多いことがあります。担当者に画面のエラーを見てもらい、要る項目を写しのモジュールに足します |
| ワークフローでロックされた取引 | REST の GET が 400 になります。明細は SuiteQL から読みますが項目が少なく、保存は NetSuite が断ります。確かめには、ロックされていない取引を使います |
| 読み取り専用の項目がエラーにならない | 実物のメタデータには `readOnly` が出ません (判定が 0 件になる) |
| % の項目の値が SuiteQL と REST で違う | 未対応 (桁の違いと見ているが未確認) |
| メタ情報の更新が 10 分ほどかかる・受注の一覧の最初のページが遅い | 既知です。更新はアカウントのレコード種別を全部読み、続けて全部の項目を SuiteQL で確かめます |
| メタ情報を更新したのにアプリに出ない | デザインを配り直します。アプリの再起動が要ることがあります (未確認) |
| Sandbox で急に認証が通らなくなった | Sandbox の M2M の設定は本番からコピーされず、Sandbox を更新すると消えます。手順 5 をやり直します |
| ログインで「このアカウントは登録されていません」 | 「ユーザー」の NetSuite従業員ID が、ログインした従業員の internal ID と一致していない |
| ログインのボタンが出ない | `NetSuiteLogin__ClientId` が空 (注釈のまま) |
| ログインの設定が読めない | `NetSuiteLogin__ServiceUrl` は https でなければ動きません |
| 呼び出しの記録を見たい | Setup > Integration > Manage Integrations > 対象のインテグレーション > Execution Log > REST Web Services (`05`)。実データが出るので、担当者が見て、会話に貼りません |

## 7. 守ること

[CLAUDE.md](../CLAUDE.md) と [Handover.md](Handover.md) の「守ること」に従います。この環境で特に気を付けること:

- **環境の特徴を出さない**: アカウントの実データ・ID・カスタム項目の名前・件数などを、リポジトリ (コード・テスト・モックのデータ・コメント・文書・コミット)・会話・スクリーンショット・外部のサービスに出しません。実物のメタ情報のファイルもリポジトリに入れません
- **秘密を出さない**: Client ID・Client Secret・Certificate ID・アカウント ID・秘密鍵・接続文字列を、会話・リポジトリに入れません。秘密鍵はリポジトリの外 (`<検証用フォルダ>\keys`) に置きます
- **レコードを削除しない**: 作成と更新だけです。削除を確かめる必要があるときは、環境の持ち主の了承を得て、そのために作った行だけを消します。作ったテストデータも消しません
- **メールや通知の出る操作をしない**: 顧客あての送信・承認などをしません。取引を作るときは送信しない指定にします
- **作った設定を伝える**: `<検証用フォルダ>\作った設定.md` を担当者が環境の持ち主に渡します

検証が終わったら、消せるものの一覧です (消すかどうかは環境の持ち主が決めます)。

| 場所 | もの |
|---|---|
| NetSuite | インテグレーション (M2M 用・ログイン用)・M2M の組と証明書 (失効させる)・検証用のロール・連携用の従業員へのロールの割り当て (従業員を新しく作ったならその従業員)・ログインする利用者に足した権限・File Cabinet のフォルダとテスト用のファイル・保存検索 |
| NetSuite (消さない) | 確かめるために作ったレコード。Id の一覧 (`<検証用フォルダ>` のファイル) を持ち主に渡します |
| 手元 | `<検証用フォルダ>` の全部 (秘密鍵・証明書・接続文字列の入ったファイル・実物のメタ情報・DB・確かめるプログラム) |
