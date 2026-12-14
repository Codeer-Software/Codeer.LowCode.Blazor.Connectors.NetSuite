# 引き継ぎ

Codeer.LowCode.Blazor.Connectors.NetSuite の作業を引き継ぐ人が、最初に読む文書です (2026-12-07 時点)。

## これは何か

Elaphos (旧称 Codeer.LowCode.Blazor・略称 CLB) のモジュールを Oracle NetSuite のレコードに結び付けるコネクターです。パッケージは 3 つです。

| パッケージ | 使う所 | 内容 |
|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.NetSuite.Server` | アプリ (サーバー) | 本体の `IDataSourceConnector` の実装 (読み出し・件数・集計 = SuiteQL、作成・更新・削除 = REST)・メタ情報のファイル・NetSuite のアカウントでのログイン |
| `Codeer.LowCode.Blazor.Connectors.NetSuite.Designer` | デザイナ | メニュー「Tools > NetSuite のメタ情報を更新」・デザインチェック・AI 用の仕様 (SpecDocs) |
| `Codeer.LowCode.Blazor.Connectors.NetSuite` | 画面 (Client) | 取引の添付ファイルのフィールド |

認証は OAuth 2.0 クライアント資格情報 (証明書を使う M2M) です。NetSuite 側にスクリプトを置く必要はありません。
同じ作りのコネクターが、ほかに Pleasanter・kintone・FileMaker・Microsoft 365 向けにあります (下の「手元に置くリポジトリ」)。

## いまの状態

**nuget.org に公開済みです (0.1.1 まで。2026-12-08 の変更 = 項目を SuiteQL で確かめる・SuiteQL に列が無い項目を REST で読む・長い文字の項目・取引のヘッダの項目の対応表の追加 は `.Server` / `.Designer` 0.1.2 で、まだ公開していません)。読み出しと、顧客・受注の作成・更新、カスタム項目・カスタムレコードの読み書きは実物の NetSuite (検証用の環境 1 つ) で確かめてあります。取引の添付ファイルと明細の行の追加・削除は、実物ではまだ確かめていません。**

| 項目 | 状態 |
|---|---|
| 公開済みの版 | `.Server` 0.1.1・`.Designer` 0.1.1・無印 0.1.0 (2026-12-05。main の `01a5c4b` と同じもの) |
| 参照している本体 | `Codeer.LowCode.Blazor` 1.3.76 (コネクターの口が入った版) |
| `.Test` (単体) | 706 件成功 (2026-12-08)。相手は HTTP の偽物 (`Harness/FakeNetSuite`) とモック (`NetSuite.Mock`) で、本体の `ModuleDataIO` を実際に通す |
| `.DesignerTest` (デザイナの GUI) | 10 件成功 (2026-12-08) |
| `.SeleniumTest` (ブラウザ) | 11 件 (2026-11-20 に全件、2026-11-30 にログインの 4 件が成功) |
| 実物での確認 | 認証・メタ情報の更新・一覧・検索・集計・詳細、顧客の作成・更新・削除 (確かめるために作った 1 件)、受注の作成と明細の数量の更新、NetSuite のアカウントでのログイン (方式 1)、カスタム項目・カスタムレコードのメタ情報・読み出し・書き込み (2026-12-08)。くわしくは [CLAUDE.md](../CLAUDE.md) の「実物で確かめたこと」 |
| 実物で未確認 | 取引の添付ファイル (F01〜F07)・明細の行を足す / 消す (`replace`)・ログインの方式 2・Production 設定の Example |

実物で確かめたのは 1 つの環境だけです。言語・時刻帯・通貨・子会社の構成が違う環境で同じに動くとは限りません。

## 準備

- Visual Studio 2022 (.NET デスクトップ開発。`.Designer`・Example のデザイナ・`.DesignerTest` が WPF のため)
- .NET 8 SDK と .NET 10 SDK (Example の Web アプリと `.SeleniumTest` が .NET 10)
- 参照するパッケージはすべて nuget.org から取れます (NuGet.config は置いていません)。clone してすぐビルドできます
- デザイナの GUI テストと Example のデザイナは、CLB のライセンスを登録したマシンで動かします
- ブラウザのテストは Chrome と、`dotnet dev-certs https --trust` 済みの開発用証明書が要ります (ログインのテストがモックを https で立てるため)

### 手元に置くリポジトリ

| リポジトリ | 要るとき |
|---|---|
| このリポジトリ | いつも。ビルドとテストはこれだけでできます (ほかのリポジトリのコードは参照していません) |
| マニュアル https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual | 本体がコネクターに渡すものの約束を確かめるとき。[データソースのコネクターを作る](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) (Web で読めます) |
| CLB の本体 `Codeer.LowCode.Blazor` (社内のリポジトリ。公開していません) | 無くても作業できます。マニュアルに書いていない細かい所を確かめたいときだけ (本体のソースのコメントが正本です) |
| Extras https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras | ログイン (`NetSuiteLoginProvider` が使う外部ログインの口・`LoginAccountStore`) を直すとき。パッケージの分け方の手本でもあります |
| Starter https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter | Example の Web アプリを作り直すとき (Cookie のホストのテンプレートを書き出したものです) |
| 同じ作りのコネクター [Pleasanter](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Pleasanter)・[kintone](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Kintone)・[FileMaker](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.FileMaker)・[M365](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.M365) | 共通の不具合を直すとき (下の「知っておくこと」) |

### ビルドとテスト

Visual Studio なら `Source/Codeer.LowCode.Blazor.Connectors.NetSuite.slnx` を開いて、ビルドとテスト エクスプローラーでの実行ができます。

コマンドなら次のとおりです (`.Designer` は WPF なので dotnet CLI ではビルドしません。Visual Studio か、その MSBuild を使います)。

```bash
cd Source
dotnet test Codeer.LowCode.Blazor.Connectors.NetSuite.Test -m:1
```

単体テストに NetSuite の環境は要りません。GUI テスト・ブラウザのテストの動かし方は [CLAUDE.md](../CLAUDE.md) の「ビルド・テスト」にあります。

NetSuite のアカウントが無くても、モック (`dotnet run --project Source/NetSuite.Mock`) にアプリとデザイナをつないで試せます ([NetSuiteMock.md](NetSuiteMock.md)・[Example.md](Example.md))。

### 実物につなぐときの接続情報

実物を相手にした自動テストは、このリポジトリにはありません (実データを読むため)。実物で確かめるときは、接続情報をリポジトリの外に置きます。
環境の作り方 (NetSuite 側の設定・Example とデザイナの接続・確かめる順) は [TestEnvironment.md](TestEnvironment.md) にあります。

- NetSuite 側の準備 (インテグレーション・証明書・ロール) は [NetSuite.md](NetSuite.md) の「1. NetSuite 側の準備」
- 秘密鍵 (PEM) はリポジトリの外に置き、接続文字列の `PrivateKeyPath` で指します
- デザイナ: `Source/Example/Design/designer.settings.Development.json` の `ConnectionStrings` (Git に入りません)
- アプリ: 環境変数 `ConnectionStrings__NetSuite`。NetSuite のアカウントでのログインは設定 `NetSuiteLogin` (ClientId / ClientSecret / ServiceUrl) を環境変数 (`NetSuiteLogin__ClientId` など) で渡します

## 読む順

1. この文書
2. [README.md](../README.md) と [NetSuite.md](NetSuite.md) — 利用者から見た使い方と制限
3. [CLAUDE.md](../CLAUDE.md) — 設計の全部 (SuiteQL への読み替え・決めてあることと理由・実物で確かめたこと・未検証の一覧)。Claude Code 用ですが、人が読む設計書でもあります
4. [TODO.md](TODO.md) — 残っている作業
5. [NetSuiteMock.md](NetSuiteMock.md)・[Example.md](Example.md) — モックとサンプルの動かし方
6. 必要なときだけ: `01`〜`06` (作り始める前の調査と、その回答)・`07_connector_review.md` (外部レビューの 6 件。対応状況は CLAUDE.md の末尾)・`07_netsuite_connector_addendum.md` (添付ファイルの調査。実物で確かめる F01〜F07 は §7)

`01`〜`06` は作り始める前の資料です。提案であって決定ではありません (食い違う所は CLAUDE.md が正)。

## 知っておくこと

### 実物とモックは違う

モックは公開資料と実物で分かったことから作ったもので、実物の全部ではありません。モックで通っても実物で通るとは限りません。
実物で前提と違った所 (日時の時刻帯・符号が逆の列・`select *` の派生表・REST の項目名と SuiteQL の列名の食い違い・ロックされた取引など) は、CLAUDE.md の「実物で確かめたこと」と「SuiteQL への読み替え」にあります。
コードを変えて実物の挙動に関わるときは、モックも同じに直します。

### 明細の列のあるモジュールに自動保存を置かない

明細 (サブリスト) は親の列 (行の JSON 配列) として見せています。足した行には NetSuite の行番号 (`line`) がまだ無いので、自動保存 (AutoSubmitField) のたびに同じ行がもう一度足されます。防げない理由は CLAUDE.md の「明細の列」にあります。

### 本体を上げたら NetSuiteConnectorTest

本体がコネクターに渡す部品の形が変わると、SuiteQL の組み立てが壊れます。本体のパッケージを上げたら `NetSuiteConnectorTest` (本体の `ModuleDataIO` を実際に通す) を流します。

### ほかのコネクターと同じ作り

Pleasanter・kintone・FileMaker などのコネクターと作りをそろえていて、同じ修正を横並びで入れてきました (2026-12-05 の 0.1.1 の「つながる前に失敗した書き込み」「接続文字列の誤りでデザイナが落ちる」など)。
添付の補助や、結合・exists・集計をメモリで行う部品は、各コネクターが写しで持っています (共通のパッケージにするのは先送りにしています)。
どれかで見つけた不具合は、ほかのコネクターにも同じものが無いかを見ます。

### メタ情報の更新は遅い

デザイナの「NetSuite のメタ情報を更新」は、アカウントのレコード種別を全部読み、続けて全部の項目を SuiteQL で確かめます (SuiteQL に列が無い項目・長い文字の項目に印を付ける)。確かめた環境 (レコードが数百・項目が数万) では 1 回に 10 分ほどかかりました。Web アプリは実行時に NetSuite から定義を読まず、デザインと一緒に配られたファイルを読みます。

## 次にやること

順番の目安です。くわしくは [TODO.md](TODO.md)。

1. **取引の添付ファイルを実物で確かめる** (F01〜F07)。NetSuite に保存検索を 1 つ作り、接続文字列の `Attachment*` に列の名前を書きます。保存検索の REST が `limit` / `offset` のページ送りを受け付けるかを先に見ます
2. **明細の行を足す・消す (`replace`) を実物で確かめる**
3. **受注の一覧が遅い原因を調べる** (実物で最初のページに 50 秒ほどかかった。原因は未調査)
4. 前提と違った所を直す (コード・モック・CLAUDE.md の「未確認」を「確かめたこと」へ)。直したら版を上げて公開 (CLAUDE.md の「リリース」)
5. 未実装 (複数選択・サブレコードなど) は、実物で形が分かってから

## 守ること

- **公開リポジトリです。** アカウント ID・URL・Client ID・証明書 ID・秘密鍵・シークレットの実物を、コード・テスト・文書・コミットに入れません (例は `1234567` と `xxxxxxxx`)
- **検証に使う NetSuite の環境の実データを持ち出しません。** 顧客・仕入先・取引の名前や ID、カスタム項目の ID や名前、件数などの環境の特徴を、リポジトリ (テスト・モックのデータ・コメントを含む)・文書・スクリーンショット・外部のサービスに入れません。値を比べるときはプログラムの中で比べ、出すのは合否と件数だけにします
- **検証用の環境では、レコードを削除しません** (作成と更新だけ)。削除を確かめる必要があるときは、環境の持ち主の了承を得て、そのために作った行だけを消します。作ったテストデータも消しません
- **メールや通知が送られる操作をしません** (顧客あての送信・承認など)。取引を作るときは、REST の本文で送信しない指定 (`toBeEmailed` を false など) にします
- 検証のために NetSuite に足した設定 (インテグレーション・ロール・証明書) は、環境の持ち主に伝えます
- 実物で確かめていないことを「確認済み」と書きません
- CLB の本体・Extras は、それぞれのリポジトリで変えます (このリポジトリの都合で直接は変えません)
- 文書は日本語。会社名の表記は Codeer

## Claude Code で作業するとき

このリポジトリのフォルダで Claude Code を開けば、[CLAUDE.md](../CLAUDE.md) が自動で読み込まれ、設計・ビルドの手順・守ることが伝わります。準備は要りません。

- 最初の依頼は「`Docs/Handover.md` と `Docs/TODO.md` を読んで、現在地を教えて」で通じます
- 設計を変えた・実物で何かが分かったときは、CLAUDE.md も一緒に直させてください (次に開いたときの前提になります)
- 実物につないで確かめるときは、実データの値を会話に出させないでください (Claude に渡すのは合否と件数だけにします)
- 個人の設定 (`.claude/settings.local.json`・`CLAUDE.local.md`) は Git に入りません。チームで共有したい設定ができたら `.claude/settings.json` に置いてコミットします
