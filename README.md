# monitorya

PC上で起動し、ブラウザーからPLCの値を確認する読み取り専用モニターです。PLCのメーカー・通信プロトコルが未確定のため、現在は**疑似PLCモード**で動作します。設定したIPアドレスへのPLC通信やPLCへの書き込みは行いません。

## 起動

1. [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) をインストールします。
2. リポジトリのルートで `dotnet run` を実行します。
3. コンソールに表示されるローカルURL（通常 `http://localhost:5000` または `http://localhost:5001`）をブラウザーで開きます。

設定と最大5,000周期分のグラフ履歴は、ユーザーのローカルアプリデータ内にSQLiteで保存されます。保存場所は `MONITORYA_DATA_DIR` 環境変数で変更できます。

### .NETが入っていないPCへの配布

開発PCで次のコマンドを実行すると、.NETランタイムを同梱した `Monitorya.exe` が作成されます（約100MB）。配布先PCには.NET 9のインストールは不要で、.NET Framework 4.8だけのWindows 10/11 x64でも動作します。

```powershell
dotnet publish .\Monitorya.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
```

`publish` フォルダー（`Monitorya.exe` と `wwwroot`）ごとコピーし、`Monitorya.exe --urls http://127.0.0.1:5080` のように起動します。

## 機能

- PLCごとの読取範囲設定（各PLC最大8枠、1枠1〜500ワード）
- モニター表示デバイスの型、表示形式、倍率、単位の設定
- グラフ系列、収集周期、表示周期数（初期1,000、最大5,000）の設定
- 読取範囲外や32bit値の複数ワード不足を含む設定検証
- 単位ごとに分けたグラフと、表示幅に応じた過去データの横スクロール
- SQLiteによる設定とグラフ履歴の永続化

実PLCの接続には、対象PLCの機種・アドレス仕様・通信プロトコルの確定が必要です。通信実装はこの疑似データ層と分離して追加できる構成です。

## KEYENCE上位リンク通信ライブラリ

`Keyence.HostLink` はUI・SQLite・ASP.NET Coreに依存しない.NET Standard 2.0クラスライブラリです（外部パッケージ依存なし）。**.NET Framework 4.8**（4.6.1以降）と.NET 9以降のどちらのソフトからも利用でき、テストも両方で実行しています。他ソフトでは `Keyence.HostLink\Keyence.HostLink.csproj` をプロジェクト参照するか、ビルドした `Keyence.HostLink.dll` を参照して利用できます。提供された「上位リンク通信マニュアル」（KVシリーズ EtherNet/IP機能、8章）の8-3〜8-7、8-17〜8-25に基づき、**RDS／WRSだけ**を実装しています。マニュアルPDF自体はリポジトリに含めません。

```csharp
using System.Net;
using Keyence.HostLink;

var transport = new UdpHostLinkTransport(
    IPAddress.Parse("192.168.0.10"), port: 8501,
    timeout: TimeSpan.FromSeconds(2));
var plc = new KeyenceHostLinkClient(transport);

long[] words = await plc.ReadAsync("DM200", 3); // RDS DM200.U 3 + CR
long[] signed = await plc.ReadAsync("DM200", 3, HostLinkDataFormat.Int16);

// 書き込みは呼び出し側で許可・対象・安全性を確認した場合だけ実行します。
await plc.WriteAsync("DM200", new long[] { 15025, -25400, 200 },
    HostLinkDataFormat.Int16); // WRS DM200.S 3 ... + CR
```

このアプリから実PLCを自動接続することはありません。モニターの疑似PLCモード、読み取り専用UIを維持し、WRSのWeb APIは公開しません。

| 形式 | ライブラリ指定 |
| --- | --- |
| `.U` 16bit符号なし | `UInt16`（既定） |
| `.S` 16bit符号あり | `Int16` |
| `.D` 32bit符号なし | `UInt32` |
| `.L` 32bit符号あり | `Int32` |
| `.H` 16bit16進 | `Hex16` |
| サフィックスなしのリレービット | `Bit` |

対応デバイスは `DM/EM/FM/ZF/W/TM/CM/VM` と `R/B/MR/LR/CR/VB` です。アドレスはKEYENCE表記を使用し、`D1000` を `DM1000` に暗黙変換しません。`W/B/VB` は16進アドレス、その他は10進アドレスです。`R/MR/LR/CR` の下2桁は00〜15のビット番号です。リレーの数値形式は16／32bitをまとめて扱うため、個数はビット数と異なります。タイマ／カウンタの複合応答やXYM表記は今回の対象外です。FLOAT32や文字列は上位リンクのサフィックスではありません。必要なら呼び出し側で読んだワード列を変換してください。

16bit／Bitは最大1,000個、32bitは最大500個をコマンドの上限として検証します。ただし**機種別上限は別途確認が必要**です。例えばKV-NC1EPの上限は256／128個、TMは512／256個です。アドレス上限もマニュアル掲載機種の最大範囲であり、接続先のCPUがその全範囲を使用できる保証ではありません。monitoryaの「1枠500ワード」制限とライブラリのコマンド上限は別のものです。

UDPは1要求ずつ送受信し、既定ポートは8501、送信末尾はCR、応答はCRLFです。タイムアウト時の遅延応答が次要求に混入しないよう要求ごとにソケットを分離します。再送は行いません。WRSがタイムアウトしても書き込み済みの可能性があり、呼び出し側で確認してください。PLCエラー（E0/E1/E4等）は `HostLinkPlcException`、不正フレーム／個数／値は `HostLinkProtocolException`、タイムアウトは `TimeoutException`、キャンセルは `OperationCanceledException` として返ります。

`IHostLinkTransport` を実装すれば、コマンド生成・応答解析を再利用して別の伝送方式にも対応できます。今回提供する実通信はUDPのみです。

検証コマンド:

```powershell
dotnet test .\Keyence.HostLink.Tests\Keyence.HostLink.Tests.csproj
dotnet build .\Monitorya.csproj
```
