# Kirinuki

画面の一部をサッと切り抜いて、クリップボード経由でどこにでも貼れる Windows 常駐アプリ。

## 使い方

| 操作 | 方法 |
|---|---|
| 撮影 | `Ctrl+Shift+2`（設定で変更可）/ トレイメニュー / メイン画面の「撮影」 |
| 範囲選択のキャンセル | `Esc` または右クリック |
| コピー | 画像右下の「コピー」/ `Ctrl+C` / 右クリックメニュー |
| 他アプリへ渡す | 画像をドラッグ＆ドロップ |
| 編集 | 「Edit」/ `Ctrl+E` |
| 書き出し | 一覧で複数選択 →「エクスポート…」 |
| グリッド表示 | ツールバーの「グリッド」。ダブルクリック / `Enter` で大きく表示。最後に使った表示は次回も維持 |

撮った画像は作業フォルダ（既定: `ピクチャ\Kirinuki`）に PNG で保存され、同時にクリップボードへコピーされます。
Edit モードの加工内容は作業フォルダ内の隠しフォルダ `.kirinuki` に保存されるので、後から描いたものを動かしたり消したりできます。

ウィンドウを閉じても最小化してもトレイに残ります（タスクバーからは消えます）。トレイアイコンをクリックすると戻ります。
終了はトレイアイコンの右クリック →「終了」。

## ビルド

必要なもの: .NET 9 SDK

```bash
dotnet test
dotnet run --project src/Kirinuki
```

インストーラー（`releases/Kirinuki-win-Setup.exe`）の作成:

```bash
powershell -ExecutionPolicy Bypass -File build/pack.ps1
```

アイコンの再生成: `powershell -ExecutionPolicy Bypass -File build/make-icon.ps1`

## 手動チェックリスト

自動テストでカバーしていない部分です。

- [ ] 各モニターで範囲選択でき、選んだ通りの範囲・サイズで保存される
- [ ] 拡大率が異なるモニター（例: 100% と 150%）の両方で範囲がずれない
- [ ] ホットキーが他アプリ使用中のとき通知が出て、設定で変更できる
- [ ] ブラウザ / Slack / Word などに `Ctrl+V` で貼れる
- [ ] インストール → スタートメニューから起動 → アンインストール
- [ ] 二重起動すると既存のウィンドウが前面に出る

## 構成

設計書: [docs/superpowers/specs/2026-09-19-screen-capture-design.md](docs/superpowers/specs/2026-09-19-screen-capture-design.md)

- `src/Kirinuki.Core` — 画面に依存しない処理（保存・履歴・編集モデル・描画）。テスト対象
- `src/Kirinuki` — WPF アプリ（トレイ・ホットキー・範囲選択・画面）
- `tests/Kirinuki.Core.Tests` — xUnit
