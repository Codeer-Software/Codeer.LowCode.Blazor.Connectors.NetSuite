# Codeer.LowCode.Blazor.Connectors.NetSuite

[Elaphos](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual) (NuGet: `Codeer.LowCode.Blazor`) のモジュールを、Oracle NetSuite のレコードに結び付けるコネクターです。

NetSuite をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順でレコードからモジュールを作れます。
一覧・検索・詳細・保存といったいつもの操作が、そのまま NetSuite の読み書きになります。

- 一覧・検索は SuiteQL、作成・更新・削除は REST のレコード操作
- 認証は OAuth 2.0 Client Credentials (証明書を使う M2M)
- NetSuite 側へのスクリプトの配備や、外部の接続ドライバーは不要

> この版は NetSuite の実アカウントでの動作確認がまだ済んでいません。検証用のアカウントで動作を確かめてから使ってください。

## 使い方

アプリ (サーバー) に `Codeer.LowCode.Blazor.Connectors.NetSuite.Server`、デザイナに `Codeer.LowCode.Blazor.Connectors.NetSuite.Designer` を追加します。

データソースに NetSuite の接続を書き、

```json
{
  "Name": "NetSuite",
  "DataSourceType": "Connector",
  "ConnectionString": "Provider=NetSuite;ServiceUrl=https://1234567.suitetalk.api.netsuite.com;ClientId=...;CertificateId=...;PrivateKeyPath=C:\\keys\\netsuite.pem"
}
```

アプリとデザイナの `DbAccessor` の `Connectors` に、NetSuite のコネクター (`NetSuiteConnector`) を渡します。

```csharp
//アプリ (サーバー)
//レコードの定義は、デザイナの Tools > NetSuite のメタ情報を更新 でデザインに保存したファイル (デザインと一緒に配られる) から読む
var metadataFile = NetSuiteMetadataFile.FromDeployedDesign(designFileDirectory);
var dbAccess = new DbAccessor(dataSources)
{
    Connectors = NetSuiteConnection.FromDataSources(dataSources).Select(e => new NetSuiteConnector(e, metadataFile)).ToArray(),
};

//デザイナ (開いているプロジェクトのメタ情報のファイルから読む)
var dbAccess = new DbAccessor(dataSources) { Connectors = NetSuiteDesignerInitializer.CreateConnectors(dataSources) };
```

NetSuite の従業員をアプリのユーザーにするときは、ログイン (Extras の `LoginAccountStore` など) にもこの `DbAccessor` を渡します。

### 取引の添付ファイル

受注などの取引に付いたファイルの一覧・ダウンロード・追加・外すを、画面のフィールド「NetSuite の添付ファイル」で扱えます。
画面 (Client) に `Codeer.LowCode.Blazor.Connectors.NetSuite` を追加し、アプリの 3 か所を結線します。

```csharp
//1. 起動時 (クライアントとサーバーの両方。デザインを読む前)
NetSuiteFieldsInitializer.Initialize();

//2. コネクターを渡した DbAccessor をコントローラーから使えるようにする (例: DataService のプロパティ)
//3. ダウンロードの口 (NetSuiteAttachmentsFieldDesign.DownloadUrl) を置く。読めるかの判定は GetAttachmentAsync が持つ
var file = await NetSuiteAttachments.GetAttachmentAsync(dbAccess, moduleDataIO, designData, module, id, field, fileId);
```

一覧には、ファイルの列を持つ保存検索を NetSuite に 1 つ作って接続文字列に書きます。保存検索が無ければ、ファイルを足すことだけができます。
手順と制限は [Docs/NetSuite.md](Docs/NetSuite.md) の「取引の添付ファイル」にあります。

取引の添付ファイルは、実環境の NetSuite では未検証です (公開資料をもとに実装し、検証用のモックで確認しています)。

設定の項目・モジュールの作り方・動きと制限は [Docs/NetSuite.md](Docs/NetSuite.md) にあります。

NetSuite のアカウントが無くても、手元で動くモック (`dotnet run --project Source/NetSuite.Mock`) にアプリとデザイナをつないで試せます。使い方と、実物と違う点は [Docs/NetSuiteMock.md](Docs/NetSuiteMock.md) にあります。

コネクターを組み込んだ Web アプリとデザインのサンプルが `Source/Example` にあります。モックにつないで動かす手順は [Docs/Example.md](Docs/Example.md) にあります。

## ライセンス

MIT
