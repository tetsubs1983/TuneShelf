# 第三者のソフトウェア / Third-party notices

TuneShelf は次のソフトウェア・データを使用しています。TuneShelf 自体のソースコードは MIT ライセンス (`LICENSE`) ですが、
以下のコンポーネントはそれぞれのライセンスに従います。

## TagLib# (TagLibSharp)

- 版: 2.3.0 (NuGet パッケージ [TagLibSharp](https://www.nuget.org/packages/TagLibSharp)。改変なし)
- ライセンス: **GNU LGPL 2.1**
- ソースコード: <https://github.com/mono/taglib-sharp>
- 用途: タグ・アートワークの読み書き
- 配布ファイルの `TuneShelf.exe` (単体版・軽量版) には `TagLibSharp.dll` が改変せずに同梱されています。差し替えたい場合は、このリポジトリのソースから
  別の版の TagLib# を参照してビルドできます

## NAudio

- 版: 2.2.1 (NuGet パッケージ [NAudio](https://www.nuget.org/packages/NAudio))
- Copyright (c) Mark Heath & Contributors
- ライセンス: **MIT**
- ソースコード: <https://github.com/naudio/NAudio>
- 用途: 内蔵プレイヤーの再生

## NAudio.Vorbis / NVorbis

- 版: NAudio.Vorbis 1.5.0 (と依存する NVorbis)
- ライセンス: **MIT**
- ソースコード: <https://github.com/naudio/Vorbis>、<https://github.com/NVorbis/NVorbis>
- 用途: Ogg Vorbis の再生

## .NET

- 単体版 (`TuneShelf.exe`・インストーラー) には .NET ランタイムが同梱されています
- Copyright (c) .NET Foundation and Contributors
- ライセンス: **MIT** (<https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>)

## Wikidata (音楽ジャンルのつながり)

- `src/Core/Data/wikidata-genres.json.gz` は [Wikidata](https://www.wikidata.org/) の音楽ジャンルの「上位のジャンル」のつながりを取得したものです
- ライセンス: **CC0 1.0** (パブリックドメイン)

## ffmpeg (同梱していません)

- APE などの再生・CD 取り込みの圧縮・音声指紋の計算には、PC にある `ffmpeg.exe` を使います (TuneShelf には含まれていません)
- ffmpeg のライセンスは入手したビルドに従います (<https://ffmpeg.org/legal.html>)

## オンラインのサービス

TuneShelf は次の公開サービスに、アーティスト名・アルバム名・曲の長さなど検索に必要な情報だけを送ります。各サービスの利用規約に従ってください。
画像・データの権利はそれぞれの権利者にあります。

- iTunes Search API (Apple) / Deezer API / MusicBrainz・Cover Art Archive / gnudb.org (CDDB) / Wikipedia (英語版) / VGMdb (vgmdb.info) /
  Google Books API / Open Library / Wikidata / AcoustID (利用者が自分の API キーを設定したときだけ)
