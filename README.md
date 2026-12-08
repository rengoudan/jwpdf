# JwSteel

JW_CAD の伏図（.jww）から鉄骨梁の加工データ（穴あけ CSV・加工図・孔伏図・見積）を作るアプリ。
旧 WinForms 版（リポジトリ直下）を .NET 10 / WPF で作り直したもので、旧プロジェクトのライブラリは参照しない。

## 構成

| プロジェクト | 役割 |
|---|---|
| `src/JwSteel.Jww` | jww ファイルの読み書き（C# のみ。旧 C++/CLI の JwwHelper の置き換え） |
| `src/JwSteel.Core` | 解析（梁・柱・切断・金物・連結・穴）、自動解析（線色の推定）、図形と JWW/CSV の出力、保存用レコード |
| `src/JwSteel.Data` | EF Core（SQLite / SQL Server）、設定・ログ、予算、Excel 出力（ClosedXML） |
| `src/JwSteel.App` | WPF の画面（実行ファイル `JwSteel.exe`） |
| `tools/JwSteel.Verify` | 確認用のコマンド（解析結果の比較、DB の往復、図面出力） |
| `server/JwSteel.UpdateServer` | 配布の管理（版・更新パッケージのアップロード、更新フィード、端末の停止／再開）。ASP.NET Core + SQLite。詳細は同フォルダの README |
| `assets/Templates` | jww / xlsx のテンプレート（ビルド時に `Templates` へコピー） |

## ビルドと実行

```powershell
dotnet build JwSteel.sln
dotnet run --project src/JwSteel.App
```

データは `%LocalAppData%\JwSteel`（`jwsteel.db`・`appconfig.json`・`logs`）に保存する。

## 配布と更新

インストーラーと更新は [Velopack](https://velopack.io/) で作る。利用者のパソコンには `%LocalAppData%\JwSteelApp` に入り（管理者権限は不要）、データは今までどおり `%LocalAppData%\JwSteel` に残る。

```powershell
# 発行 → 完全パッケージ・差分パッケージ・Setup.exe を作る → 管理サーバーへ下書きとしてアップロード
toolselease.ps1 -Version 1.2.0 -ServerUrl https://（管理サーバー） -Upload -Token （アップロード用トークン）
```

- 管理サーバー（`server/JwSteel.UpdateServer`）で下書きを beta → stable の順に公開する。
- `-ServerUrl` は実行ファイルに埋め込まれる。指定しないビルド（`dotnet run` など）は、更新の確認も端末の登録もしない。
- アプリは起動時と 6 時間ごとに端末コードを管理サーバーへ送り、新しい版があればダウンロードする。入れ替えは終了時、または画面下の「更新して再起動」。
- 管理サーバーで停止された端末は起動できない。つながらない時は最後に確かめた結果に従う。
- 版の番号・端末コード・受け取る更新（安定版／先行版）は「設定 → バージョン」。
- 環境変数 `JWSTEEL_DATA` にフォルダを指定すると、データの場所を変えられる（普段のデータに触れずにインストールや更新を試す時に使う）。

## 使い方の流れ

1. 「顧客」で顧客を登録（設計設定＝線色。自動解析なら図面から確かめる）
2. 「工事」で工事を追加 → 「図面を取り込む」で階ごとの .jww を解析
3. 階を開く → 梁を開いて穴の列を確認・調整（移動・面の変更・削除・手動の穴の追加、いつでも元に戻せる）
4. 梁 JW・孔伏図・ブレース施工図・加工 CSV・Excel を出力（`出力フォルダ\工事\階\jww|csv|excel`）
5. 「予算」で見積を作成して Excel 出力

## 動作確認

```powershell
# 全画面を一時データで開き、画面の画像と出力一式を残して終了する（普段のデータには触れない）
src\JwSteel.App\bin\Debug\net10.0-windows\JwSteel.exe --smoke 図面.jww 出力フォルダ
```
