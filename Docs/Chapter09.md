# Chapter 09：Render Graph への移行と、レンダーターゲットを理解するワイプ演出

この章では、Chapter 08 で作った輪郭線を Render Graph 版に移行し、ワイプ演出を実装します。その前提として、Unity の描画が「どこに絵を描き、どの順番で処理されるか」を整理します。

前提として、フォワードレンダリング、頂点シェーダーとピクセルシェーダーの役割、物理ベースのピクセル計算は理解しているものとします。一方で、GPU の状態管理（PSO）やリソースの遷移（バリア）は詳しくないものとして説明します。これらは Unity と Render Graph が自動で管理するため、この章では「読む」と「書く」の宣言だけを理解すれば十分です。

> この章は Render Graph が有効な本プロジェクトで行います。Chapter 08 の `URP_COMPATIBILITY_MODE` は使いません。

---

## 0. 移行前の確認と最終的なファイル構成

Chapter 08 の 0 章で `URP_COMPATIBILITY_MODE` を設定している場合は、この章を始める前に次の作業を行ってください。

### 0.1 作業の前提

| 確認項目 | 対処 |
| :--- | :--- |
| `URP_COMPATIBILITY_MODE` が設定されている | Player 設定の Scripting Define Symbols から削除する。残っていると `RecordRenderGraph` が呼ばれず、この章のパスが動きません |
| Graphics 設定で Compatibility Mode が有効 | 無効にし、Render Graph が有効な状態にする |
| `EmptyRendererFeature` が `PC_Renderer` に登録されている | 0.2 の手順で登録を外してからファイルを削除する |
| `Chapter08/OutlinePass.cs` が存在する | 削除する（0.3 参照） |

> **補足**：Render Graph と Compatibility Mode は、パスの書き方を決める 2 つの方式です。両方が混ざると、どちらの方式でもパスが正しく動きません。この章を始める前に、どちらか一方に揃えます。

### 0.2 EmptyRendererFeature の削除手順

1. `Assets/Settings/PC_Renderer.asset` を選択する
2. Inspector の Renderer Feature 一覧で **Empty Renderer Feature** を選び、右上のメニュー（⋮）から **Remove** を選ぶ
3. 同じ手順で `Mobile_Renderer.asset` からも外す（登録している場合のみ）
4. `Assets/ShaderProgramming/Chapter08/EmptyRendererFeature.cs` と `.meta` を削除する

登録したままファイルを消すと、Inspector に `Missing` の表示が残ります。必ず先に登録を外してください。

### 0.3 OutlinePass の重複を解消する

Chapter 08 の `OutlinePass.cs`（Execute 版）と、本章の `OutlinePass.cs`（Render Graph 版）は、同じ名前のクラス `OutlinePass` を定義しています。同名のクラスは 1 つしか持てないため、Chapter 08 のほうを削除します。

| 残すファイル | 判断 |
| :--- | :--- |
| `Assets/ShaderProgramming/Chapter09/OutlinePass.cs` | **残す**（本章の Render Graph 版） |
| `Assets/ShaderProgramming/Chapter08/OutlinePass.cs` | **削除する**（Execute 版） |

削除後に `CS0101：型 'OutlinePass' は既に定義されています` が消えていれば完了です。

### 0.4 RenderGraphBlitUtil.cs を作成する

2.4 で説明する `RenderGraphBlitUtil` は、輪郭線とワイプの両方から呼び出されます。ファイル名とクラス名は `RenderGraphBlitUtil` で一致させ、`Assets/ShaderProgramming/Chapter09/` に保存します。

### 0.5 最終的なファイル構成

| ファイル | 場所 | 状態 |
| :--- | :--- | :--- |
| `OutlineFullscreen08.shader` | Chapter08 | 変更なし |
| `OutlineRendererFeature.cs` | Chapter08 | `Dispose` を変更（2.5） |
| `OutlinePass.cs` | Chapter09 | Render Graph 版として新規作成（2.3） |
| `RenderGraphBlitUtil.cs` | Chapter09 | 新規作成（2.4） |
| `OutlinePass.cs`（Execute 版） | Chapter08 | 削除（0.3） |
| `EmptyRendererFeature.cs` | Chapter08 | 削除（0.2） |
| `Dither08.shader` / `Stealth08.shader` / `StealthController.cs` | Chapter08 | 変更なし |
| `NdotLDebug09.shadergraph` | Chapter09 | 新規作成（7 章） |
| `NormalCheck09_Lit.shadergraph` | Chapter09 | 新規作成（7.8 任意課題） |
| `WipeFullscreen09.shader` / `WipeRendererFeature.cs` / `WipeController.cs` | Chapter09 | 新規作成（8 章） |

---

## 1. 学習目標

- レンダーターゲット（描画先）が何かを説明できる
- レンダーターゲットの種類（カラー、深度、一時）の違いを説明できる
- 描画先を設定する方法と、途中で切り替える方法を説明できる
- 読み取りと書き込みを同じテクスチャで行えない理由を説明できる
- URP の 1 フレームの描画の流れを、順番に説明できる
- Unity 固有のクラス（RenderPipelineAsset、UniversalRendererData、ScriptableRendererFeature、ScriptableRenderPass、RenderGraph など）の役割を説明できる
- Render Graph Viewer で、パスとリソースの読み書きを確認できる
- Unlit Shader Graph で法線とライトの内積（N·L）を可視化し、生成コードと対応づけられる
- ワイプ演出を実装し、進行度を C# から制御できる

---

## 2. 描画の基礎：レンダーターゲットとは

### 2.1 画面は「描画先のテクスチャ」に書かれている

フォワードレンダリングでは、頂点シェーダーが頂点を画面上の位置に変換し、ピクセルシェーダーが各画素の色を決めます。では、その色はどこに書かれるのでしょうか。

答えは**レンダーターゲット（Render Target）**です。レンダーターゲットとは、描画結果を書き込む先のテクスチャのことです。画面に表示される最終画像も、最終的にはテクスチャとして作られています。

```mermaid
flowchart LR
    V["頂点シェーダー<br/>頂点の位置を決める"] --> R["ラスタライザ<br/>三角形を画素に分解"]
    R --> P["ピクセルシェーダー<br/>画素の色を決める"]
    P --> T["レンダーターゲット<br/>色を書き込む先のテクスチャ"]
    T --> S["画面に表示"]
```

> **たとえ**：レンダーターゲットは「キャンバス」です。ピクセルシェーダーは「絵の具を塗る手」にあたります。キャンバスを別のものに替えれば、同じ手順で別の絵が描けます。

### 2.2 レンダーターゲットの 3 種類

URP で扱う主なレンダーターゲットは次の 3 つです。

| 種類 | 中身 | 主な役割 |
| :--- | :--- | :--- |
| **カラー（Color）** | RGBA の色 | 画面の見た目そのもの |
| **深度（Depth）** | 各画素の奥行き | 前後関係の判定（手前の物体が奥の物体を隠す処理） |
| **一時（Temporary）** | 途中の計算結果 | 画像処理の途中経過を保存する（ワイプ、輪郭線、ブルームなど） |

**深度バッファ**について補足します。3D の描画では、同じ画素に複数の物体が重なることがあります。そこで各画素に「カメラからどれだけ遠いか」を記録し、より手前の色だけを残します。この記録が深度バッファです。深度テクスチャとして読み出せば、画像処理で物体の輪郭を判定することもできます（輪郭線で使用）。

### 2.3 フレームバッファとは

カメラが最終的に画面に出す描画先を、**フレームバッファ（Frame Buffer）**と呼びます。URP では、カメラの描画先（Camera Color）がフレームバッファにあたります。フレームバッファは、表示用に用意された特別なレンダーターゲットと考えてください。

画像処理（後処理）を加える場合、フレームバッファを直接書き換えるのではなく、一度別のテクスチャに書き出し、結果を戻す方法が一般的です。この理由は 2.5 で説明します。

### 2.4 描画先を設定する

描画先は、「どのテクスチャに書くか」を指定することで決まります。Unity の描画では、設定の場所が 3 段階に分かれています。

| 設定の場所 | 内容 | 本章での扱い |
| :--- | :--- | :--- |
| **Pipeline Asset**（`PC_RPAsset`） | HDR を使うか、深度テクスチャを作るか、解像度を何倍にするか | 0 章で確認する |
| **Camera** | 描画先を画面にするか、別の Render Texture にするか | 通常は Camera Color（画面）のまま |
| **Render Pass（コード）** | このパスが書き込むテクスチャ、読み取るテクスチャ | 本章の中心 |

**Pipeline Asset での確認**

1. `Assets/Settings/PC_RPAsset.asset` を選択する
2. **Depth Texture** が有効になっていることを確認する（輪郭線で深度を使うため）
3. **HDR** が有効になっていることを確認する（ブルームなどで明るさを扱うため）

**コードでの指定**

Render Graph では、パスの中で次のように書き込み先を指定します。

```csharp
builder.SetRenderAttachment(temp, 0); // 0 番目のカラーの書き込み先を temp にする
```

`SetRenderAttachment` の第 2 引数は出力の番号です。複数のテクスチャに同時に書くときは、0、1、2 と番号を増やします（MRT と呼ばれ、G-Buffer で使います）。

### 2.5 描画先を切り替えると何が起きるか

あるパスで `temp` に書き、次のパスで `source` に書くと、描画先が切り替わります。このとき、GPU は前の描画が終わるのを待ち、次の描画に使う状態へ切り替えます。この切り替えは Unity と Render Graph が自動で行うため、開発者が手で命令を書く必要はありません。

ただし、開発者が守るべき決まりが 1 つあります。

> **同じテクスチャを「読みながら、同じテクスチャに書く」ことはできない。**

理由は、読んでいる画素と書き換えている画素が混ざり、結果が予測できなくなるからです。例えば、画面の左側を書き換えた後に右側を読むと、読む値がどちらの状態か分からなくなります。

```mermaid
flowchart LR
    subgraph NG["NG：同じテクスチャを読みながら書く"]
        A1["source"] -->|読む| P1["パス"]
        P1 -->|書く| A1
    end
    subgraph OK["OK：読むテクスチャと書くテクスチャを分ける"]
        B1["source"] -->|読む| P2["パス1"]
        P2 -->|書く| B2["temp"]
        B2 -->|読む| P3["パス2"]
        P3 -->|書く| B1
    end
```

この「読む先と書く先を分ける」考え方が、2.3 で一時テクスチャを使う理由です。輪郭線もワイプも、この 2 段階で処理しています。

---

## 3. URP の描画パイプライン全体の流れ

### 3.1 1 フレームの流れ

Unity は毎フレーム、カメラごとに画面を描き直します。URP での 1 フレームの流れは、おおむね次のとおりです。

```mermaid
flowchart TD
    A["1. カリング<br/>カメラに映る物体だけを選ぶ"] --> B["2. シャドウ<br/>ライト視点で影の情報を作る"]
    B --> C["3. 不透明物（Opaque）<br/>手前から奥へ描き、深度を記録"]
    C --> D["4. スカイボックス<br/>空を描く"]
    D --> E["5. 半透明物（Transparent）<br/>奥から手前へ描く"]
    E --> F["6. ポストプロセス<br/>画面全体への画像処理"]
    F --> G["7. 最終出力<br/>フレームバッファを画面へ"]
```

| 段階 | 行われること | 本章との関係 |
| :--- | :--- | :--- |
| カリング | 見えない物体を除外する | 開発者は意識しない |
| シャドウ | 影の情報を作る | Chapter 07 で扱った |
| 不透明物 | 物体を描き、深度を記録する | 深度テクスチャの元になる |
| スカイボックス | 背景の空を描く | 開発者は意識しない |
| 半透明物 | 透ける物体を描く | 描く順番が重要 |
| ポストプロセス | 画面全体に画像処理をかける | **輪郭線はここの直前に挿入** |
| 最終出力 | 画面に表示する | ワイプはここの直後に挿入 |

### 3.2 描画の順番は「Render Queue」で決まる

Shader の `Queue` タグや、マテリアルの **Render Queue** は、描画の順番の目安になる数値です。

| Queue 名 | 値 | 内容 |
| :--- | :--- | :--- |
| Background | 1000 | 背景（空など） |
| Geometry | 2000 | 通常の不透明物（既定値） |
| AlphaTest | 2450 | 穴あきの不透明物 |
| Transparent | 3000 | 半透明物 |
| Overlay | 4000 | UI など最後に描く物 |

不透明物は手前から奥へ描くと、奥の画素を無駄に計算しないで済みます。半透明物は奥から手前へ描かないと、背景との合成が正しくなりません。このため、Queue による分類が必要になります。

### 3.3 パイプラインの設定の階層

URP では、描画の設定が次の 4 段階の階層で作られています。

```mermaid
flowchart TD
    A["RenderPipelineAsset<br/>描画全体の基本設定"] --> B["UniversalRendererData<br/>描画の段取り（工程表）"]
    B --> C["ScriptableRendererFeature<br/>自作の工程の登録口"]
    C --> D["ScriptableRenderPass<br/>工程の中身"]
    D --> E["RenderGraph<br/>依存関係の整理と実行"]
```

これは、工場にたとえると次のようになります。

| 工場のたとえ | Unity の用語 | 役割 |
| :--- | :--- | :--- |
| 工場の方針書 | RenderPipelineAsset（`PC_RPAsset`） | 影の品質、深度、HDR などの全体設定 |
| 製造ラインの工程表 | UniversalRendererData（`PC_Renderer`） | 工程の順番を決める |
| 工程表への項目追加 | ScriptableRendererFeature | 自作の工程を工程表に差し込む |
| 工程の作業内容 | ScriptableRenderPass | 実際に何をするかを書く |
| 段取り係 | RenderGraph | 工程どうしの依存関係を整理して実行する |

> **初学者への注意**：「どこで設定を変えるか」に迷ったら、影や深度の全体設定は Pipeline Asset、工程の順番は Renderer Data、自作の処理は Feature の項目、と覚えてください。

---

## 4. Render Graph の仕組み

### 4.1 Execute 方式と Render Graph 方式の違い

Chapter 08 の Execute 方式では、パスの実行時にその場で描画命令を書いていました。Render Graph では、処理を 2 つに分けます。

| 方式 | 書き方 | 特徴 |
| :--- | :--- | :--- |
| Execute（従来方式） | 実行時に `CommandBuffer` へ命令を書く | 直感的だが、一時テクスチャの管理と順番の管理を開発者が行う |
| Render Graph | 宣言（RecordRenderGraph）と実行（SetRenderFunc）に分ける | 読み書きの宣言から依存関係を自動で把握し、一時テクスチャの寿命も自動で管理する |

### 4.2 3 つの段階

Render Graph は、1 フレームの処理を次の 3 段階で行います。

```mermaid
flowchart LR
    A["Record（記録）<br/>RecordRenderGraph()<br/>予定を宣言する"] --> B["Compile（整理）<br/>結果が使われないパスを削除<br/>テクスチャの寿命を計算"]
    B --> C["Execute（実行）<br/>SetRenderFunc の中身を順に実行"]
```

| 段階 | 料理のたとえ | 開発者が意識すること |
| :--- | :--- | :--- |
| Record | レシピを書く | 読むテクスチャと書くテクスチャを、正しく宣言する |
| Compile | 段取りを組む | 結果が使われないパスは自動で消える |
| Execute | 実際に調理する | `SetRenderFunc` の中では、Record 時にまとめた値だけを使う |

**注意**：Record の段階では、まだ画面は描かれません。ここで書くのは「どのテクスチャをどう使う予定か」だけです。実際の描画は Execute の段階で行われます。このため、`SetRenderFunc` の中で `this` の変数を直接読むと、実行時の値が使われて想定と違う結果になることがあります。値は `PassData` という箱に入れて渡します。

### 4.3 PassData：パスに値を運ぶ箱

```csharp
class PassData
{
    public TextureHandle source;
    public Material material;
}
```

Record の中で `passData` に値を入れ、`SetRenderFunc` のラムダ式（`(data, ctx) => { ... }`）の中で `data` から取り出します。Record と Execute の時間差を、この箱が橋渡ししています。

### 4.4 TextureHandle：テクスチャの引換券

Render Graph では、テクスチャを直接扱わず、`TextureHandle` という引換券で扱います。

| 型 | 中身 | 使う場面 |
| :--- | :--- | :--- |
| `RenderTexture` | 実体のテクスチャ | Unity の従来の型。手動で作成と解放を行う |
| `RTHandle` | 実体のテクスチャを包む型 | Chapter 08 の Execute 方式で使用 |
| `TextureHandle` | Render Graph が管理するテクスチャの引換券 | Render Graph の中で使う。作成と解放は Render Graph が行う |

`TextureHandle` は「このテクスチャは後で使う」という約束にすぎません。実際のメモリは Compile の段階で割り当てられ、使い終わると再利用されます。このため、解放処理（Release）は書く必要がありません。

### 4.5 読み書きの宣言

パスの中では、次の 2 種類の宣言を行います。

| 宣言 | 意味 | 例 |
| :--- | :--- | :--- |
| `builder.UseTexture(tex)` | このテクスチャを**読む** | 入力画像、深度テクスチャ |
| `builder.SetRenderAttachment(tex, n)` | このテクスチャに**書く**（n 番目の出力） | 処理結果の書き込み先 |

Render Graph はこの宣言から、「このパスの前に、読むテクスチャの準備が終わっていなければならない」と判断し、実行順序を決めます。宣言が不足すると、順序が崩れて描画結果が黒くなったり、前フレームの結果が映ったりします。

### 4.6 Render Graph の見方

`Window > Analysis > Render Graph Viewer` で、1 フレームのパス、読み書き、テクスチャの寿命を確認できます。

| 確認項目 | 見るポイント |
| :--- | :--- |
| パス一覧 | 実行の順番。`Outline08` がどこに入っているか |
| 読み書きの矢印 | どのパスがどのテクスチャを読み、書いたか |
| テクスチャの寿命 | 作られてから使われなくなるまで |
| 削除されたパス | 結果が使われず、実行されなかったパス |

#### 概念図

次の図は、輪郭線の 2 パスを Render Graph Viewer で見たときの概念図です。

![Render Graph の概念図](images/chapter09_rendergraph_viewer.svg)

- `Outline08` は `Camera Color` と `Depth` を読み（R）、`_OutlineTemp` に書きます（W）
- `Outline08 Copy` は `_OutlineTemp` を読み（R）、`Camera Color` に書き戻します（W）
- `_OutlineTemp` は、書かれてから読まれるまでの間だけ生きています

---

## 5. Unity 固有のクラスの解説

本章で登場する主なクラスを、役割ごとに整理します。

### 5.1 パイプラインの設定に関わるクラス

| クラス | 役割 | 本教材のアセット |
| :--- | :--- | :--- |
| `UniversalRenderPipelineAsset` | URP の全体設定（影、深度、HDR、解像度） | `PC_RPAsset.asset` |
| `UniversalRendererData` | 描画の段取り（工程表）を持つ。Feature の登録先 | `PC_Renderer.asset` |
| `UniversalRenderPipelineGlobalSettings` | プロジェクト全体で共有する設定と内部シェーダーの参照 | `Settings/` 内 |

### 5.2 自作の処理に関わるクラス

| クラス | 役割 |
| :--- | :--- |
| `ScriptableRendererFeature` | 工程表に差し込む登録口。Pass を作り、キューに入れる |
| `ScriptableRenderPass` | 1 つの工程の中身。`RecordRenderGraph` に処理を書く |
| `RenderPassEvent` | 工程を差し込む位置を表す列挙型（例：`AfterRenderingPostProcessing`） |
| `ScriptableRenderer` | 工程表そのもの。`EnqueuePass` で Pass を入れる |

### 5.3 Render Graph に関わるクラス

| クラス・型 | 役割 |
| :--- | :--- |
| `RenderGraph` | 1 フレームの工程全体を管理する本体 |
| `ContextContainer` | URP がフレームごとに用意した情報の入れ物（`frameData`） |
| `UniversalResourceData` | カラー、深度などの主要なテクスチャを取り出せる情報。`frameData.Get<T>()` で取得する |
| `TextureHandle` | Render Graph が管理するテクスチャの引換券 |
| `TextureDesc` | テクスチャの大きさ、形式、名前などの設定。`GetTextureDesc` で既存の設定を写し取れる |
| `RasterGraphContext` | `SetRenderFunc` の中で受け取る実行用の情報。`ctx.cmd` で GPU への命令を書く |

### 5.4 描画の補助に関わるクラス

| クラス | 役割 |
| :--- | :--- |
| `Blitter` | テクスチャを別のテクスチャへ転送する。マテリアルを通すと画像処理になる |
| `CoreUtils` | マテリアルの作成と破棄を安全に行う補助クラス |
| `Material` | Shader に値（色、数値、テクスチャ）を渡す入れ物 |
| `ProfilingSampler` | Frame Debugger や Profiler で処理の名前を表示するための印 |

### 5.5 Blitter の使い方

`Blitter.BlitTexture` は、画面全体を覆う三角形（フルスクリーン三角形）を描き、入力テクスチャの各画素をシェーダーで処理して出力先に書きます。

```csharp
Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, 0);
```

| 引数 | 意味 |
| :--- | :--- |
| `ctx.cmd` | GPU への命令を書き込む箱 |
| `data.source` | 入力テクスチャ |
| `new Vector4(1, 1, 0, 0)` | 拡大率（x, y）と、ずらし量（z, w）。この値なら画面全体をそのまま使う |
| `data.material` | 画素を加工するマテリアル（省略するとそのままコピー） |
| `0` | マテリアル内の Pass の番号 |

---

## 6. Chapter 08 輪郭線の Render Graph 版への移行

### 6.1 移行の対象と対象外

| 項目 | 移行の要否 | 理由 |
| :--- | :--- | :--- |
| `OutlinePass.cs`（Chapter08） | 削除する | Execute 版。同名のクラスが重複するため |
| `OutlinePass.cs`（Chapter09） | 新規作成 | Render Graph 版の本体 |
| `OutlineRendererFeature.cs` | `Dispose` だけ変更 | 一時テクスチャを Render Graph が管理するため |
| `OutlineFullscreen08.shader` | 変更しない | `Blitter` から呼べる書き方のまま動く |
| `Stealth08.shader` / `StealthController.cs` | 変更しない | マテリアルだけで動作するため |
| `Dither08.shader` | 変更しない | 同上 |

### 6.2 Execute と RecordRenderGraph の対応

| Chapter 08（Execute） | Chapter 09（Render Graph） | 役割 |
| :--- | :--- | :--- |
| `Execute` 内の `Blitter.BlitCameraTexture` | `AddRasterRenderPass` と `SetRenderFunc` | 処理の予定と実行を分ける |
| `RTHandle` を作って `Release` | `renderGraph.CreateTexture` | 一時テクスチャは Render Graph が管理する |
| `ConfigureInput(Depth)` | `builder.UseTexture(depth)` | 読むテクスチャをパスごとに宣言する |
| `cameraColorTargetHandle` | `UniversalResourceData.activeColorTexture` | カメラのカラーを `TextureHandle` で取得する |

### 6.3 OutlinePass（Render Graph 版）

`Assets/ShaderProgramming/Chapter09/OutlinePass.cs` を次の内容で作成します。

```csharp
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class OutlinePass : ScriptableRenderPass
{
    Material _material;
    OutlineRendererFeature.Settings _settings;

    class PassData
    {
        public TextureHandle source;
        public Material material;
    }

    public OutlinePass()
    {
        // 深度テクスチャを使うことを URP に伝える
        ConfigureInput(ScriptableRenderPassInput.Depth);
    }

    public void Setup(Material material, OutlineRendererFeature.Settings settings)
    {
        _material = material;
        _settings = settings;
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        if (_material == null) return;

        UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

        // 設定値は Record の時点でマテリアルへ書き込む（Execute で使われる）
        _material.SetColor("_OutlineColor", _settings.outlineColor);
        _material.SetFloat("_Threshold", _settings.threshold);
        _material.SetFloat("_Sharpness", _settings.sharpness);
        _material.SetFloat("_Thickness", _settings.thickness);

        TextureHandle source = resourceData.activeColorTexture;
        TextureHandle depth = resourceData.cameraDepthTexture;

        // カメラと同じ形式の一時テクスチャを用意する（深度は不要）
        TextureDesc desc = renderGraph.GetTextureDesc(source);
        desc.name = "_OutlineTemp";
        desc.clearBuffer = false;
        desc.depthBufferBits = DepthBits.None;
        TextureHandle temp = renderGraph.CreateTexture(desc);

        // パス 1：source と depth を読み、輪郭を重ねた結果を temp へ書く
        using (var builder = renderGraph.AddRasterRenderPass<PassData>("Outline08", out var passData))
        {
            passData.source = source;
            passData.material = _material;

            builder.UseTexture(source);           // 読む
            builder.UseTexture(depth);            // 読む
            builder.SetRenderAttachment(temp, 0); // 書く

            builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
            {
                Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, 0);
            });
        }

        // パス 2：temp の結果を、カメラのカラーへ戻す
        RenderGraphBlitUtil.AddCopyPass(renderGraph, temp, source, "Outline08 Copy");
    }
}
```

**フルスクリーンシェーダーと通常の頂点/Fragment シェーダーの違い**

| 観点 | 通常のオブジェクト用シェーダー | フルスクリーンシェーダー（本節） |
| :--- | :--- | :--- |
| 描画対象 | メッシュ（モデル） | 画面全体（1 枚の画像） |
| 入力の中心 | 頂点属性（位置・法線・UV） | 画面 UV と直前のカラー（`_BlitTexture`） |
| 頂点処理 | モデルごとに頂点変換が必要 | `Blit.hlsl` 側の共通処理を利用し、画面全体を走査 |
| 深度設定 | `ZTest`/`ZWrite` が見え方に影響 | `ZTest Always` + `ZWrite Off` で前面合成として扱う |
| 主な用途 | 物体の材質表現 | ポストエフェクト、画面演出（ワイプ等） |

このシェーダーは「物体を描く」のではなく、「すでに描かれた画面に対して後処理する」用途です。そのため `Cull Off / ZWrite Off / ZTest Always` という設定になります。

**WipeRendererFeature.cs と WipeFullscreen09.shader の関係**

- `WipeRendererFeature.cs` は **いつ実行するか** を決める側です（`RenderPassEvent.AfterRenderingPostProcessing` など）。
- `WipeFullscreen09.shader` は **何を描くか** を決める側です（Progress からワイプ形状を計算）。
- Feature/Pass がフレームごとにマテリアル値（`_Progress` など）を設定し、そのマテリアルを使って本シェーダーが実行されます。

役割分担としては、次の対応になります。

1. C#（Feature/Pass）: 入力テクスチャの指定、出力先の指定、実行タイミングの指定
2. Shader（WipeFullscreen09）: 1 ピクセルごとの色計算（どこを覆うか、縁をどう描くか）

**入力バッファとレンダーターゲットはどこで設定するか**

- 入力バッファ（読む側）は、`WipePass.RecordRenderGraph` の `source = resourceData.activeColorTexture` と `AddCopyPass(renderGraph, source, temp, "Wipe09", _material)` で指定されます。
- 中間ターゲットは、同じく `RecordRenderGraph` 内の `TextureDesc` / `CreateTexture`（`_WipeTemp`）で宣言されます。
- 出力先（書く側）は、`AddCopyPass(renderGraph, temp, source, "Wipe09 Copy")` により、最終的に `activeColorTexture`（その時点のカメラカラー）へ戻します。

DirectX の知識に寄せて言うと、ここで開発者が直接バリアやヒープを操作するのではなく、「どのテクスチャを読む/書くか」を宣言し、実際の遷移管理は Render Graph 側に任せる形です。

**コードの要点**

```mermaid
flowchart LR
    S["source<br/>カメラの画面"] -->|"読む（パス1）"| O["輪郭線の計算"]
    D["depth<br/>深度"] -->|"読む（パス1）"| O
    O -->|"書く（パス1）"| T["temp<br/>_OutlineTemp"]
    T -->|"読む（パス2）"| C["コピー"]
    C -->|"書く（パス2）"| S
```

#### なぜ 2 パスに分けるのか

`source` を読みながら `source` に書くと、2.5 で述べた「読みながら書く」問題が起きます。そのため、輪郭線の計算結果をいったん `temp` に書き、その結果を `source` に戻します。

#### 注意点

- `RecordRenderGraph` は毎フレーム呼ばれるため、重い処理を書かない
- `SetRenderFunc` の中で `_settings` などのフィールドを直接読まない。必要な値は `PassData` 経由で渡す
- 読むテクスチャを `UseTexture` で宣言し忘れると、前フレームの結果や黒い画面になる

> **API の版による差**：`_CameraDepthTexture` の取得方法は URP のバージョンで変わることがあります。Package Manager の **Universal RP → Samples** にある Render Graph のサンプルと照合してください。

### 6.4 RenderGraphBlitUtil.cs

コピーの処理は 2 つのパスで使うため、共通化します。

```csharp
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

public static class RenderGraphBlitUtil
{
    class PassData
    {
        public TextureHandle source;
        public Material material;
    }

    // src を dst へ転送する。material を渡すと、加工しながら転送する
    public static void AddCopyPass(RenderGraph renderGraph, TextureHandle src, TextureHandle dst,
                                   string passName, Material material = null)
    {
        using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var passData))
        {
            passData.source = src;
            passData.material = material;

            builder.UseTexture(src);
            builder.SetRenderAttachment(dst, 0);

            builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
            {
                if (data.material != null)
                    Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, 0);
                else
                    Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), 0f, false);
            });
        }
    }
}
```

**処理の流れ（クラスとメソッドの位置づけ）**

- `OutlinePass` は **クラス**、`new OutlinePass()` で作られたものが **オブジェクト（インスタンス）** です。
- `OutlinePass()` はコンストラクタです。ここで `ConfigureInput(ScriptableRenderPassInput.Depth)` を呼ぶと、「このパスは深度を読む」と URP に登録されます。
- `Setup(...)` は `OutlineRendererFeature.AddRenderPasses(...)` から呼ばれます。ここでマテリアルや設定値を、そのフレームで使うために渡します。
- `RecordRenderGraph(...)` は、URP が毎フレーム・カメラごとに呼びます。ここでは「実行」ではなく「宣言」を行います。
- `builder.SetRenderFunc(...)` に渡したラムダは、Render Graph の Execute 段階で呼ばれます。ここで初めて `Blitter.BlitTexture(...)` が GPU 命令として発行されます。

**`ConfigureInput(ScriptableRenderPassInput.Depth)` はいつ効くか**

`ConfigureInput` 自体は `OutlinePass` 生成時（コンストラクタ）に呼ばれます。URP はその情報を使って、該当カメラのフレームで深度テクスチャが必要かを判断し、必要なら深度を用意します。つまり、深度そのものを作る処理はコンストラクタ内で即実行されるのではなく、フレーム処理の組み立て時に反映されます。

**`RecordRenderGraph` に何を書くか**

`RecordRenderGraph` には、次の 3 種類だけを書くと整理しやすくなります。

1. `frameData` から入力リソースを取得する（`UniversalResourceData` など）
2. 必要な一時リソースを宣言する（`TextureDesc` → `CreateTexture`）
3. パスの読み書き宣言と実行関数を登録する（`UseTexture` / `SetRenderAttachment` / `SetRenderFunc`）

**`TextureHandle` と `TextureDesc` の関係**

- `TextureDesc` は「どんなテクスチャが必要か」という **設計図** です（サイズ、フォーマット、深度の有無など）。
- `TextureHandle` は Render Graph 内でそのテクスチャを指す **参照名（ハンドル）** です。
- `CreateTexture(desc)` で「設計図」から「参照名」が作られ、以後のパスはその `TextureHandle` を使って読み書き対象を宣言します。

**なぜこの組み合わせの設計になっているか（設計意図）**

- 1 つの型に「仕様」と「実体参照」を混ぜると、役割が曖昧になります。`TextureDesc`（仕様）と `TextureHandle`（参照）を分けることで、Record 段階での宣言が明確になります。
- Render Graph は Record の後で Compile/Allocate を行うため、先に必要条件（`TextureDesc`）だけを集める設計が有利です。これにより、寿命計算やメモリ再利用を自動化できます。
- `TextureHandle` は「実メモリそのもの」ではなく「このフレーム内での論理的な受け渡し先」です。これにより、実際の割り当て場所や再利用は Render Graph 側で最適化できます。
- DirectX で言うと、開発者は「どんなリソースが必要か」「どこで読む/書くか」を宣言し、低レベルな遷移管理（バリアや配置最適化）はシステムに委ねる、という責務分離になっています。

**`SetRenderFunc` はどこから起動されるか**

開発者が直接呼ぶのではなく、Render Graph の Execute 段階で内部的に呼ばれます。Render Graph は依存関係を解決した順に各パスの `SetRenderFunc` を実行し、`RasterGraphContext` の `cmd`（`CommandBuffer`）へ描画命令を積みます。

### 2.5 OutlineRendererFeature の変更点

`Assets/ShaderProgramming/Chapter08/OutlineRendererFeature.cs` の `Dispose` から、`_pass?.Dispose();` を削除します。

```csharp
protected override void Dispose(bool disposing)
{
    CoreUtils.Destroy(_material);
}
```

一時テクスチャは Render Graph が解放するため、Feature 側で解放する処理は不要になります。`Create` と `AddRenderPasses` はそのまま動きます。

> 補足：`Setup` は通常、この `AddRenderPasses` 内で `pass.Setup(...)` として呼びます。`EnqueuePass` の前に設定を渡すことで、そのフレームで使う値が `RecordRenderGraph` に届きます。

### 2.6 Renderer Data への登録と確認

1. `Assets/Settings/PC_Renderer.asset` を選択する
2. Inspector の **Add Renderer Feature** から **OutlineRendererFeature** を追加する（既に一覧にある場合は不要）
3. **Shader** 欄の ◎ ボタンから `OutlineFullscreen08` を選ぶ。一覧に無ければ Project からドラッグ＆ドロップする
4. **Render Pass Event** が `Before Rendering Post Processing` であることを確認する

Shader 欄が None のままだと、輪郭線は描かれません。

### 6.7 確認

1. Game ビューで、物体の縁に黒い線が出ていることを確認する
2. `Window > Analysis > Render Graph Viewer` で、`Outline08` と `Outline08 Copy` が表示されていることを確認する

| 症状 | 確認すること |
| :--- | :--- |
| CS0101（型の重複） | Chapter08 の `OutlinePass.cs` が残っている（0.3） |
| CS0103（RenderGraphBlitUtil がない） | 0.4 のファイル作成を行う |
| 画面が黒い | 読むテクスチャの `UseTexture` 宣言、source と temp の役割 |
| 線が出ない | Shader 欄、Render Pass Event、Depth Texture の有効化 |

---

## 7. Shader Graph の基礎：法線とライトの内積を可視化する

### 7.1 目標

Shader Graph は、ノードを線でつないでシェーダーを作るツールです。ここでは、ライトの向きと表面の向きの内積（N·L）を、デバッグ用の色として表示します。

> **重要**：このグラフは、N·L を確かめるための「デバッグ表示」です。物体を Lambert で照らす完成品ではありません。N·L を Base Color に掛けて光っているように見せる作業は行いません。

### 7.2 Unlit と Lit の違い

この図は「上から順に毎回手で呼ぶ」という意味ではなく、**役割の階層図**です。実際には URP がフレームごとに全体を進行し、開発者は `Renderer Feature` / `ScriptableRenderPass` の実装を差し込む形になります。

### 3.2 1 フレームの流れ

```mermaid
flowchart LR
    S["Shadow"] --> O["Opaque"]
    O --> K["Skybox"]
    K --> T["Transparent"]
    T --> P["PostProcessing"]
    P --> OL["Outline08<br/>(BeforeRenderingPostProcessing)"]
    OL --> W["Wipe09<br/>(AfterRenderingPostProcessing)"]
    W --> F["Final Blit"]
```

Chapter 08 で示した流れに、本章の 2 つの独自パスを加えた構成です。輪郭線は Post Processing の前、ワイプは Post Processing の後に入ります。

この流れは **1 フレームごと** に繰り返されます。Play 中は毎フレーム、URP がこの順序に沿って必要なパスを自動実行します。

### 3.3 Record・Compile・Execute

Render Graph は、1 フレームの処理を 3 段階に分けます。

```mermaid
flowchart LR
    A["Record<br/>RecordRenderGraph()<br/>パスとリソースを宣言"] --> B["Compile<br/>不要なパスを削除<br/>リソースの寿命を計算"]
    B --> C["Allocate<br/>寿命が重ならないリソースは<br/>同じメモリを再利用"]
    C --> D["Execute<br/>SetRenderFunc を順に実行<br/>GPU へ命令を発行"]
```

| 段階 | 行われること | 開発者が意識すること |
| :--- | :--- | :--- |
| Record | パスの登録、リソースの作成と読み書きの宣言 | 読み書きを正しく `UseTexture` / `SetRenderAttachment` で宣言する |
| Compile | 誰も読まないパスの削除、寿命の計算 | 結果を使わないパスは自動で消えるため、Viewer で確認する |
| Allocate | 一時テクスチャの確保と再利用 | 手動で `Release` する必要がない |
| Execute | 実際の描画 | `SetRenderFunc` の中では、Record 時の値だけを使う |

Execute 方式では、この 3 段階が 1 つにまとまっていました。Render Graph はこれを分けたことで、リソースの再利用と不要パスの削除を自動で行えるようになっています。

初学者向けに言い換えると、`RecordRenderGraph` までは「実行予約の登録」で、GPU が実際に動くのは `Execute` 段階だけです。3.1 の図で最後だけ「実行」に見えるのはこのためです。

### 3.4 Render Graph の 3 要素

| 要素 | 内容 | 本章での例 |
| :--- | :--- | :--- |
| **パス（Pass）** | 1 回の描画・処理の単位 | `Outline08`、`Wipe09` |
| **リソース（Resource）** | パス間で受け渡すテクスチャなど | `activeColorTexture`、`_OutlineTemp` |
| **依存（Dependency）** | どのパスがどのリソースを読み、書くか | 読み書きの宣言（`UseTexture`、`SetRenderAttachment`） |

依存関係が宣言されると、Render Graph は「このパスの結果は次のパスで使われる」ことを理解します。逆に、宣言が不足していると、正しい順序で実行されず、描画結果が壊れます。

つまり 3.4 までで行っているのは主に「設定（宣言）」であり、実際の描画命令は各パスの `SetRenderFunc` が Execute 段階で呼ばれるときに発行されます。

### 3.5 UniversalResourceData と ContextContainer

`RecordRenderGraph` の引数 `frameData`（`ContextContainer`）には、URP がフレームごとの情報を格納しています。よく使うのは次のとおりです。

| 取得するもの | 中身 | 用途 |
| :--- | :--- | :--- |
| `UniversalResourceData` | カラー・深度・シャドウなどの `TextureHandle` | 入力と出力のリソースを取得する |
| `UniversalCameraData` | カメラの種類、解像度など | 描画対象のカメラを判定する |
| `UniversalLightData` | ライトの情報 | ライトを使うパスで参照する |

```csharp
UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
```

`activeColorTexture` は現在のカメラの描画先で、Post Processing の段階によって指す先が変わることがあります。値を取得する位置を、パスの順番と合わせて確認してください。

**これらはどこで設定されるか（Unity エディタとの関係）**

- `ContextContainer` の中身は、URP がそのフレームのカメラ情報から組み立てます。手動で new するものではありません。
- `UniversalResourceData.cameraDepthTexture` が使えるかどうかは、Pipeline Asset / Renderer の深度設定に依存します（Depth Texture が無効なら期待した入力が得られません）。
- `activeColorTexture` がどの実体を指すかは、Render Pass Event（例：Before/After Post Processing）と、その時点までに実行済みのパスで決まります。
- つまり、**エディタ上の設定（Pipeline Asset, Renderer Data, Renderer Feature の Event）** が、`frameData.Get<...>()` で取得できる内容とタイミングに直接影響します。

### 3.6 Execute 方式と Render Graph 方式の比較

| 項目 | Execute（Compatibility Mode） | Render Graph |
| :--- | :--- | :--- |
| 処理の書き方 | 実行時に `CommandBuffer` へ命令を書く | 宣言（Record）と実行（RenderFunc）を分ける |
| 一時テクスチャ | `RTHandle` を手動で確保・解放する | `CreateTexture` で宣言し、寿命は自動管理 |
| 依存関係 | 開発者が順序を管理する | 読み書きの宣言から自動で把握する |
| 不要パス | 残る | 結果が使われなければ削除される |
| 方式の状態 | 廃止予定 | 現在の標準 |

**初学者向けの読み方**

- 右列（Render Graph）は「設定して登録する書き方」です。実行順は URP + Render Graph が決めます。
- 左列（Execute）は「その場で命令を積む書き方」です。順番管理の責任が開発者側に寄ります。
- Chapter 09 では、**結果が同じでも書き方と責務分担が違う**ことを理解するのが目的です。

---

> **Lit で Lambert を組まない理由**：Lit は、Normal と Base Color を与えると URP が拡散反射と鏡面反射を計算します。Base Color に N·L を掛けると、ライトが二重に計算されて暗くなるため、Lit では N·L を自分で組みません。

### 7.3 作成手順

1. `Assets/ShaderProgramming/Chapter09/` で右クリックし、`Create > Shader Graph > URP > Unlit Shader Graph` を選ぶ
2. 名前を `NdotLDebug09` にする
3. ダブルクリックして開く

Viewer は「そのフレームで Render Graph がどう組み立てられたか」を見る画面です。コードの行順ではなく、依存関係を解決した実行順で表示されます。

> 補足：表示内容はフレームごとに変わります。カメラ切り替えや描画対象の有無で、表示されるパス数が変わるのは正常です。

**確認する項目**

| 領域 | 内容 |
| :--- | :--- |
| パス一覧 | 実行順。`Outline08` が Post Processing の前後のどこにあるか |
| 読み取り・書き込み | 各パスが、どのリソースを読み、どのリソースに書いたか |
| リソースの寿命 | 一時テクスチャがいつ作られ、いつ使われなくなるか |
| 削除されたパス | 結果が使われず、実行されなかったパス |

最初は次の順で見ると混乱しにくくなります。

1. パス一覧で `Outline08` / `Outline08 Copy` の順序を確認する
2. `Outline08` を選び、入力（Read）に `Camera Color` と `Depth` があるか確認する
3. 出力（Write）に `_OutlineTemp` があるか確認する
4. `Outline08 Copy` 側で `_OutlineTemp` を読んで `Camera Color` に戻しているか確認する

### 4.2 Render Graph の見え方（概念図）

次の SVG は、Render Graph Viewer の見え方を簡略化した概念図です。上の行に実行順のパス、左の列にリソースを並べ、各セルで読み書きを示しています。

![Render Graph の概念図](images/chapter09_rendergraph_viewer.svg)

**読み取りのポイント**

1. `Outline08` は、`Camera Color` と `Depth` を読み（R）、`_OutlineTemp` に書き（W）ます。
2. `Outline08 Copy` は、`_OutlineTemp` を読み、`Camera Color` に書き戻します。
3. `_OutlineTemp` の寿命は、書き込みから読み取りまでの間だけです。その後は、同じメモリを別のリソースに再利用できます。
4. `Camera Color` は全体にわたって使われるため、寿命が最も長くなります。

ここでの「R/W」は、DirectX のリソース状態を手動遷移する操作を書くという意味ではなく、**Render Graph に依存関係を宣言した結果の表示**です。バリアやヒープ管理は内部で処理され、通常は手動記述しません。

### 4.3 Frame Debugger での確認

Frame Debugger でも Render Graph のパスを確認できます。Render Graph 版では、パスの名前は `AddRasterRenderPass` に指定した文字列で表示されます。Execute 方式のときに見えていた `ScriptableRenderer.Execute` の項目は、Render Graph を使うと表示が変わります。

**Frame Debugger の見方（最小手順）**

1. Play 中に Frame Debugger を有効化する
2. イベント一覧で `Outline08` / `Outline08 Copy` を探す（`passName` がそのまま手掛かりになる）
3. `Outline08` 選択時に、描画結果が `_OutlineTemp` 相当の中間結果になっているか確認する
4. `Outline08 Copy` 選択時に、最終的に `Camera Color` に反映されることを確認する

Render Graph Viewer は「依存関係と寿命の確認」に強く、Frame Debugger は「実行された描画イベントの逐次確認」に強い、という使い分けが有効です。

---

## 5. Render Graph の利用方法

### 5.1 パスの種類

| パスの種類 | 登録する API | 用途 |
| :--- | :--- | :--- |
| **Raster** | `AddRasterRenderPass<T>` | 描画（ラスタライズ）を行う。フルスクリーン処理、MRT（複数出力）に使う |
| **Unsafe** | `AddUnsafePass<T>` | `CommandBuffer` を直接扱う。柔軟だが、依存関係の検査が弱い |
| **Compute** | `AddComputePass<T>` | Compute シェーダーを実行する（Chapter 13 で扱う） |

本章では Raster パスを使います。フルスクリーン処理では、ほとんどの場合これで足ります。

**なぜまず Raster から始めるのか**

- フルスクリーン効果は「1 枚の入力テクスチャを読んで 1 枚の出力へ書く」形が多く、Raster が最も素直に対応できます。
- `Unsafe` は自由度が高い反面、Render Graph に依存関係が伝わりにくく、初学者が順序不整合を起こしやすくなります。
- まず Raster で依存宣言の書き方に慣れると、後で Compute/Unsafe を使うときも「何を読む/書くか」を整理しやすくなります。

### 5.2 基本の手順

### 7.4 完成時のノード構成

```mermaid
flowchart TD
    A["1. リソースを取得<br/>frameData.Get&lt;UniversalResourceData&gt;()"] --> B["2. 一時テクスチャを宣言<br/>renderGraph.CreateTexture(desc)"]
    B --> C["3. パスを登録<br/>AddRasterRenderPass&lt;PassData&gt;"]
    C --> D["4. 読み書きを宣言<br/>UseTexture / SetRenderAttachment"]
    D --> E["5. 描画処理を定義<br/>SetRenderFunc"]
```

この順番を守る理由は、Render Graph が「依存関係を先に理解してから実行計画を立てる」仕組みだからです。先に `SetRenderFunc` の中身だけ書いても、`UseTexture` / `SetRenderAttachment` の宣言が不足していると、正しい実行順やリソース寿命を計算できません。

### 5.3 テンプレート

```csharp
public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
{
    // 1. リソースを取得
    UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
    TextureHandle source = resourceData.activeColorTexture;

    // 2. 一時テクスチャを宣言（寿命は Render Graph が管理）
    TextureDesc desc = renderGraph.GetTextureDesc(source);
    desc.name = "_MyTemp";
    desc.clearBuffer = false;
    desc.depthBufferBits = DepthBits.None;
    TextureHandle temp = renderGraph.CreateTexture(desc);

    // 3〜5. パスを登録し、読み書きを宣言し、描画処理を定義する
    using (var builder = renderGraph.AddRasterRenderPass<PassData>("MyPass", out var passData))
    {
        passData.source = source;

        builder.UseTexture(source);          // 読む
        builder.SetRenderAttachment(temp, 0); // 書く

        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            // ここで GPU 命令を発行する
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), 0f, false);
        });
    }
}
```

テンプレートをそのまま使う意図は、毎回の実装で「取得→宣言→登録→実行」の骨格を固定し、宣言漏れを防ぐためです。初学者の段階では、最初にこの型を崩さないほうが不具合を減らせます。

### 5.4 よくある誤り

| 誤り | 症状 | 対処 |
| :--- | :--- | :--- |
| 読むリソースを `UseTexture` で宣言していない | 描画結果が前のフレームのものになる、または黒くなる | 読む前に必ず宣言する |
| 同じリソースを読み書きに同時に使う | エラーまたは不定の結果 | 一時テクスチャを経由して 2 段階に分ける |
| `SetRenderFunc` の中で `this` のフィールドを読む | 実行時の値が反映されない | 必要な値は PassData に入れるか、Record 時にマテリアルへ反映する |
| 一時テクスチャを `Release` しようとする | コンパイルエラーまたは未定義の動作 | Render Graph が管理するため、解放処理を書かない |
| 深度を使うのに Depth Texture を有効にしていない | `_CameraDepthTexture` が黒または無効 | Pipeline Asset の Depth Texture を有効にする |

**なぜこの誤りが起きるか**

- `UseTexture` 宣言漏れ：Render Graph 側は「その入力を使う事実」を知らないため、依存順を正しく組めません。
- 同時 Read/Write：同一リソースの前後関係が同一パス内で曖昧になり、ハードウェア依存の不定結果になりやすいです。
- `this` フィールド参照：Record 時点の値と Execute 時点の値が一致する保証がなく、フレーム遅延で食い違います。
- 手動 `Release`：Render Graph は寿命を内部計算して再利用するため、外部からの解放はモデルと衝突します。
- Depth 無効：深度入力が存在しないため、輪郭計算の基準が得られず、判定が崩れます。

### 5.5 MRT（複数の出力先）

同じパスで複数のテクスチャに書くこともできます。G-Buffer（Chapter 11）では、この方法で法線・アルベドなどを同時に書きます。

```csharp
builder.SetRenderAttachment(gBuffer0, 0);
builder.SetRenderAttachment(gBuffer1, 1);
builder.SetRenderAttachment(gBuffer2, 2);
```

**なぜ出力番号とアタッチ順が重要か**

- `SetRenderAttachment(tex, index)` の `index` は、シェーダー側の出力先（`SV_Target0`, `SV_Target1`, ...）と 1 対 1 で対応します。
- たとえば「法線は `SV_Target1` に出す」設計なのに、C# 側で法線テクスチャを `index=2` に割り当てると、後段の読み取りが想定とずれて破綻します。
- Render Graph は依存関係と寿命を管理しますが、「どの意味のデータをどの番号へ書くか」までは自動で判断しません。ここは実装者が一致させる必要があります。

初学者向けには、次のように固定ルールを決めると安全です。

1. `Target0=Albedo`、`Target1=Normal`、`Target2=Material` のように役割を先に定義する
2. シェーダー出力 (`SV_TargetN`) と `SetRenderAttachment(..., N)` を同じ番号でそろえる
3. 後段パスの入力参照も同じ対応表で確認する

---

## 6. Shader Graph の基本

**手順 1：Normal Vector を追加し、Space を World にする**

1. Graph エリアで右クリックし、`Normal Vector` を追加する
2. ノードの **Space** を `Object` から **World** に変える

> World にする理由：Main Light Direction はワールド空間の向きです。法線も同じ空間にそろえないと、内積の意味が変わります。

**手順 2：Main Light Direction を追加する**

右クリックして `Main Light Direction` を追加します。出力は **Direction(3)** です。

> 候補に見つからない場合は、Custom Function で `GetMainLight().direction` を返す方法で代用します。

**手順 3：Dot Product を作り、2 つの入力をつなぐ**

1. `Dot Product` を追加する
2. Normal Vector の出力を、Dot Product の **A(3)** へつなぐ
3. Main Light Direction の出力を、Dot Product の **B(3)** へつなぐ

> 符号に注意：A と B の間に Negate（符号反転）を挟まないでください。URP の `Light.direction` は「表面からライトへ向かう」向きで、そのまま使うのが正しい値です。反転すると、明るい面と暗い面が入れ替わります。

**手順 4：Saturate を作る**

1. `Saturate` を追加し、Dot Product の出力を In(1) へつなぐ

> 内積は、ライトの裏側で負になります。負の明るさは表示できないため、0 に丸めます。

**手順 5：Fragment の Base Color へつなぐ**

Saturate の出力を、Master Stack の **Base Color(3)** へつなぎます。1 成分の値は、自動的に RGB に広げられて白黒の濃淡になります。

**手順 6：保存して確認する**

Ctrl + S で保存し、Main Preview で球の明暗を確認します。ライトを真上から当てると上が白く、横では灰色、裏側では黒くなるのが正しい状態です。

![](https://github.com/user-attachments/assets/a7f86928-1cc3-425e-bf1a-3648a995c420)

### 7.6 生成コードを読む（View Generated Shader）

Shader Graph は、ノードの接続を HLSL に変換します。Shader の Inspector にある **View Generated Shader** を開き、次の内容を探してください。

```hlsl
// 生成コードの例（変数名は Unity のバージョンにより異なる）
float3 normalWS = IN.WorldSpaceNormal;                 // Normal Vector（World）
float3 lightDir = GetMainLight().direction;            // Main Light Direction
float nDotL = dot(normalWS, lightDir);                 // Dot Product
float3 result = saturate(nDotL);                       // Saturate
```

**課題**：`dot(normalWS, lightDir)` を探し、次の 3 点を答えてください。

1. `normalWS` と `lightDir` は、どちらもワールド空間の値か
2. `lightDir` の前に `-`（符号反転）が付いていないか
3. `saturate(...)` は、ノードの Saturate と対応しているか

### 7.7 Scene で明暗を確かめる

1. Scene に Sphere を置き、`NdotLDebug09` のマテリアル（Create > Material で作成し、Shader 欄でこのグラフを選ぶ）を割り当てる
2. Directional Light の Rotation を変え、球の明暗がライトの方向に応じて移動するか確認する

| ライトの向き | 期待する見え方 |
| :--- | :--- |
| 真上から当たる | 球の上半分が白く、下半分が黒い |
| 横から当たる | 当たっている側が白く、反対側が黒い |

明暗が逆のときは、Dot Product の前に符号反転がないか、Normal Vector の Space が World かを確認してください。

### 7.8 Lit の入力と対応づける（任意課題）

Unlit で確かめた内積は、Lit の内部で URP が行っている計算の一部です。

| Unlit で確かめた要素 | Lit での対応 | 役割 |
| :--- | :--- | :--- |
| Normal Vector（World） | Master Stack の **Normal (Tangent Space)** | 表面の向き。URP がワールド空間へ変換する |
| Main Light Direction | URP が内部で取得する `Light.direction` | ライトの向き |
| Dot Product と Saturate | URP の拡散反射計算（N·L） | ライトに向いている度合い |
| Base Color（色） | Master Stack の **Base Color** | 表面の色 |

#### 法線マップを Lit に接続する手順

1. `Create > Shader Graph > URP > Lit Shader Graph` で `NormalCheck09_Lit` を作成する
2. Project で法線マップ画像（例：`GlidNormal`）を選び、Inspector で次を設定して Apply する
   - **Texture Type**：`Normal map`
   - **sRGB (Color Texture)**：オフ
3. Blackboard で **Texture2D** プロパティを追加し、**Default Value** に法線マップを割り当てる
4. Graph エリアに **Sample Texture 2D** を追加し、**Type** を `Normal` にする
5. Texture2D プロパティの出力を、Sample Texture 2D の **Texture(T2)** へつなぐ
6. （任意）**Tiling And Offset** を入れ、UV を 5 × 5 に繰り返す
7. Sample Texture 2D の **RGBA(4)** を、Master Stack の **Normal (Tangent Space)(3)** へつなぐ
8. **Base Color には何もつながない**（法線マップの色を Base Color に入れると、模様の色が見えるだけで凹凸の確認にならない）
9. Ctrl + S で保存し、マテリアルを Scene の球に割り当てる
10. Directional Light の Rotation を X = 40、Y = 60 程度にして、Scene で凹凸の明暗を確認する

> **注意**：Normal From Texture ノードは高さマップ（グレースケール）から法線を作るノードで、法線マップの読み込みには使いません。Sample Texture 2D の Type を `Normal` にするのが正しい手順です。

#### 確認の目安

| 結果 | 判断 |
| :--- | :--- |
| 凹凸の明暗がライトに応じて動く | 正常 |
| 球が一様に見える | Tiling を 1 にする、ライトを横から当てる、Scene で拡大して確認する |
| 何をしても変化しない | Sample Texture 2D の Type、GlidNormal の Texture Type、マテリアルの Shader 欄を確認する |

---

## 8. ワイプ演出の実装（Render Graph）

### 8.1 演出の設計

ワイプは、画面の一部を別の色で覆って場面転換を表す演出です。

| モード | 覆われ方 |
| :--- | :--- |
| Iris（アイリス） | 中心から円状に閉じる |
| Horizontal（水平） | 左から右へ覆う |

進行度 `_Progress` を 0 から 1 へ動かすと、覆われる範囲が広がります。境界には、光る縁を付けます。

```mermaid
flowchart LR
    P["進行度 Progress<br/>0 → 1"] --> R["境界 R = 1 - Progress<br/>1 → 0"]
    D["画面上の位置 d<br/>中心 0、端 1"] --> C{"d が R より外側？"}
    R --> C
    C -->|"はい：覆う"| WC["WipeColor"]
    C -->|"いいえ：見える"| SC["元の画像"]
    R --> E["境界付近<br/>EdgeColor で縁を描く"]
```

**R = 1 - Progress の理由**：進行度 0 では境界が画面の外（R = 1）にあり、何も覆いません。進行度 1 では境界が中心（R = 0）まで縮み、全体を覆います。

### 8.2 シェーダー（WipeFullscreen09.shader）

`Assets/ShaderProgramming/Chapter09/WipeFullscreen09.shader` を作成します。

```shaderlab
Shader "ShaderProgramming/Chapter9/WipeFullscreen09"
{
	Properties
	{
		_WipeColor ("Wipe Color", Color) = (0,0,0,1)
		_EdgeColor ("Edge Color", Color) = (1,0.6,0.1,1)
		_Progress ("Progress", Range(0,1)) = 0
		_EdgeWidth ("Edge Width", Range(0,0.1)) = 0.02
		_Softness ("Softness", Range(0.001,0.3)) = 0.03
		_Mode ("Mode (0=Iris,1=Horizontal)", Float) = 0
	}

	SubShader
	{
		Tags { "RenderPipeline"="UniversalPipeline" }

		Cull Off
		ZWrite Off
		ZTest Always

		Pass
		{
			Name "WipeFullscreen"

			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag

			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

			half4 _WipeColor;
			half4 _EdgeColor;
			float _Progress;
			float _EdgeWidth;
			float _Softness;
			float _Mode;

			half4 Frag(Varyings input) : SV_Target
			{
				float2 uv = input.texcoord;

				// 中心からの距離 d を 0〜1 にする
				float d;
				if (_Mode < 0.5)
				{
					// Iris：画面の縦横比を補正した円形の距離
					float aspect = _ScreenParams.x / _ScreenParams.y;
					float2 p = (uv - 0.5) * float2(aspect, 1.0);
					float halfDiag = 0.5 * length(float2(aspect, 1.0));
					d = length(p) / halfDiag;
				}
				else
				{
					// Horizontal：左から右へ 0〜1
					d = uv.x;
				}

				// 境界 R：Progress 0 で 1（覆わない）、Progress 1 で 0（全部覆う）
				float R = 1.0 - _Progress;

				// 覆う領域（境界を少しぼかして滑らかにする）
				float mask = smoothstep(R - _Softness, R + _Softness, d);

				// 縁：境界付近だけを強める。完全に開いた状態・覆った状態では消す
				float active = step(0.001, _Progress) * step(_Progress, 0.999);
				float edge = (1.0 - smoothstep(0.0, _EdgeWidth, abs(d - R))) * active;

				// 元の画像（_BlitTexture は直前までの描画結果）
				half3 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv).rgb;

				half3 col = lerp(scene, _WipeColor.rgb, mask);
				col = lerp(col, _EdgeColor.rgb, edge);
				return half4(col, 1.0h);
			}
			ENDHLSL
		}
	}
}
```

#### コードの読み方

| 部分 | 意味 |
| :--- | :--- |
| `_BlitTexture` | Blitter が入力として渡すテクスチャ（直前までの画像） |
| `d` | 画面の各位置が中心から離れている度合い（0〜1） |
| `R` | 覆いの境界。`d` が `R` より大きい場所が覆われる |
| `smoothstep` | 0 から 1 へなめらかに変化させる関数。境界のギザギザを消す |
| `lerp(a, b, t)` | `t` が 0 なら `a`、1 なら `b` を返す。2 回重ねて「画像 → 覆い → 縁」の順に塗る |

> 以降の 9.3〜9.6 も同じ前提で読みます。C# 側は「パイプラインへの登録と入出力の宣言」、シェーダー側は「画素計算」を担当します。

### 9.3 Renderer Feature と Render Pass（WipeRendererFeature.cs）

`Assets/ShaderProgramming/Chapter09/WipeRendererFeature.cs` を作成します。Feature と Pass を同じファイルに入れています。

```csharp
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class WipeRendererFeature : ScriptableRendererFeature
{
    public enum WipeMode { Iris = 0, Horizontal = 1 }

    [System.Serializable]
    public class Settings
    {
        public RenderPassEvent renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
        public Shader shader;
        public WipeMode mode = WipeMode.Iris;
        public Color wipeColor = Color.black;
        public Color edgeColor = new Color(1f, 0.6f, 0.1f, 1f);
        [Range(0f, 0.1f)] public float edgeWidth = 0.02f;
        [Range(0.001f, 0.3f)] public float softness = 0.03f;
    }

    // 進行度（0 = 全部見える、1 = 全部覆われる）。WipeController から書き換える
    public static float Progress;

    public Settings settings = new Settings();

    WipePass _pass;
    Material _material;

    public override void Create()
    {
        CoreUtils.Destroy(_material);
        _material = settings.shader != null ? CoreUtils.CreateEngineMaterial(settings.shader) : null;

        _pass = new WipePass
        {
            renderPassEvent = settings.renderPassEvent
        };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (_material == null) return;
        if (renderingData.cameraData.cameraType != CameraType.Game) return;

        _pass.Setup(_material, settings);
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing)
    {
        CoreUtils.Destroy(_material);
    }
}

public class WipePass : ScriptableRenderPass
{
    Material _material;
    WipeRendererFeature.Settings _settings;

    public void Setup(Material material, WipeRendererFeature.Settings settings)
    {
        _material = material;
        _settings = settings;
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        if (_material == null) return;

        UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

        // 値は Record の時点でマテリアルへ書き込む
        _material.SetFloat("_Progress", WipeRendererFeature.Progress);
        _material.SetColor("_WipeColor", _settings.wipeColor);
        _material.SetColor("_EdgeColor", _settings.edgeColor);
        _material.SetFloat("_EdgeWidth", _settings.edgeWidth);
        _material.SetFloat("_Softness", _settings.softness);
        _material.SetFloat("_Mode", (float)_settings.mode);

        TextureHandle source = resourceData.activeColorTexture;

        TextureDesc desc = renderGraph.GetTextureDesc(source);
        desc.name = "_WipeTemp";
        desc.clearBuffer = false;
        desc.depthBufferBits = DepthBits.None;
        TextureHandle temp = renderGraph.CreateTexture(desc);

        // パス 1：source を読み、ワイプを重ねて temp へ書く
        RenderGraphBlitUtil.AddCopyPass(renderGraph, source, temp, "Wipe09", _material);

        // パス 2：temp の結果を、カメラのカラーへ戻す
        RenderGraphBlitUtil.AddCopyPass(renderGraph, temp, source, "Wipe09 Copy");
    }
}
```

#### 設計のポイント

- **`Progress` が static な理由**：教材として、C# からの値の受け渡しを単純にするためです。複数のカメラや複数のワイプを扱う場合は、Settings 側に持たせる設計に変えてください。
- **Record で値を書き込む理由**：`RecordRenderGraph` の時点の値が、そのフレームの描画に使われます。

### 8.4 進行度を制御する（WipeController.cs）

`Assets/ShaderProgramming/Chapter09/WipeController.cs` を作成します。

```csharp
using UnityEngine;
using UnityEngine.InputSystem;

public class WipeController : MonoBehaviour
{
    [Tooltip("進行度が変化する速さ（1 秒あたり）")]
    public float speed = 1.5f;

    [Tooltip("true なら覆う方向、false なら戻す方向へ動く")]
    public bool covering = true;

    void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame)
        {
            covering = !covering;
        }

        float target = covering ? 1f : 0f;
        WipeRendererFeature.Progress = Mathf.MoveTowards(
            WipeRendererFeature.Progress, target, speed * Time.deltaTime);
    }
}
```

`Mathf.MoveTowards` は、目標値へ 1 フレームあたり一定量だけ近づける関数です。値が急に変わらず、なめらかに動きます。

**使い方**：Hierarchy で `Create Empty` を作り、名前を `WipeManager` にして、`WipeController` を Add Component します。

### 8.5 Renderer Data への登録

1. `Assets/Settings/PC_Renderer.asset` を選択する
2. **Add Renderer Feature** から **WipeRendererFeature** を追加する
3. 次の値を設定する

| 項目 | 設定値 |
| :--- | :--- |
| Render Pass Event | `After Rendering Post Processing` |
| Shader | `WipeFullscreen09` |
| Mode | `Iris` |
| Wipe Color | 黒 |
| Edge Color | オレンジ |

### 8.6 確認

1. Play し、Space キーを押す
2. 画面が中心から円状に覆われ、境界にオレンジの縁が出ることを確認する
3. Mode を `Horizontal` にして、左から右へ覆われることを確認する
4. Render Graph Viewer で、`Wipe09` と `Wipe09 Copy` が `Outline08` の後に並ぶことを確認する

| 確認項目 | 期待する状態 |
| :--- | :--- |
| 進行度 0 | 画面が通常どおり見える |
| 進行度 1 | 画面全体が Wipe Color で覆われる |
| 途中 | 境界にオレンジの縁が見える |
| 輪郭線と併用 | 輪郭線の上にワイプが重なる |

### 8.7 Shader Graph 版との比較

| 項目 | C# の Render Pass（本章） | Full Screen Pass + Shader Graph |
| :--- | :--- | :--- |
| 作成の手間 | C# とシェーダーの両方を書く | シェーダーだけをグラフで作る |
| 制御 | 複数パスや複数テクスチャを扱える | 1 枚のフルスクリーン処理に限られる |
| 値の受け渡し | static 変数やマテリアルのプロパティ | グラフの Exposed プロパティ |
| 学習の目的 | Render Graph の仕組みを理解する | 見た目を試行錯誤する |

---

## 9. トラブルシューティング

| 症状 | 原因と対処 |
| :--- | :--- |
| CS0101：型 'OutlinePass' は既に定義されている | Chapter08 の `OutlinePass.cs` を削除する（0.3） |
| CS0103：'RenderGraphBlitUtil' が存在しない | 6.4 のファイルを作成し、ファイル名とクラス名を一致させる |
| `RecordRenderGraph` の警告が出る | `EmptyRendererFeature` が残っている（0.2）。`URP_COMPATIBILITY_MODE` が有効（0.1） |
| パスが実行されない | `URP_COMPATIBILITY_MODE` が有効のまま。Render Graph 版は呼ばれない |
| Feature が Missing と表示される | 削除したスクリプトが Renderer Data に残っている。Remove する |
| 輪郭線やワイプが黒い | `UseTexture` の宣言不足、または source と temp の役割の取り違え |
| 深度を使っても線が出ない | Depth Texture が無効、Shader 欄が None |
| ワイプが覆わない | Progress が 0 のまま。`WipeController` が付いているか確認する |
| 縁が画面全体に出る | `_EdgeWidth` が大きすぎる |
| Iris が楕円に見える | Game ビューの解像度、`_ScreenParams` の縦横比補正を確認する |
| Space キーに反応しない | Input System の設定、Game ビューのフォーカスを確認する |
| NdotLDebug09 の明暗が逆 | Dot Product の前に符号反転がある（7.7 参照） |
| 法線マップの凹凸が見えない | Sample Texture 2D の Type、Texture Type、Base Color に接続していないかを確認する（7.8） |

---

## 10. まとめ

- レンダーターゲットは、描画結果を書く先のテクスチャである。画面はフレームバッファというレンダーターゲットに書かれる
- レンダーターゲットには、カラー、深度、一時の 3 種類があり、用途に応じて使い分ける
- 描画先は、Pipeline Asset（全体設定）、Camera（出力先）、Render Pass（パスごとの書き込み先）の 3 段階で決まる
- 同じテクスチャを読みながら書くことはできない。読む先と書く先を分け、一時テクスチャを経由させる
- URP の 1 フレームは、カリング、シャドウ、不透明物、スカイボックス、半透明物、ポストプロセス、最終出力の順で進む。自作の処理は `RenderPassEvent` で差し込む位置を決める
- Unity のクラスは、アセット（設定）、Renderer Data（工程表）、Feature（登録口）、Pass（作業）、RenderGraph（段取り）の階層で関係している
- Render Graph は、Record、Compile、Execute の 3 段階で動く。`TextureHandle` と読み書きの宣言により、テクスチャの寿命と実行順が自動で決まる
- Shader Graph の Unlit で N·L を可視化すると、ライトの向きと符号、座標空間の意味を確かめられる。Lit では N·L を自分で組まず、Normal や Base Color の入力を URP に渡す
- ワイプは、進行度から境界を作り、なめらかな遷移と縁の線を重ねる演出である。レンダーターゲットを 2 段階で切り替える典型例として、Render Graph の理解に役立つ

次の第 10 章では、Volume と Post Processing を扱い、本章で学んだレンダーターゲットの切り替えを、ブルームのような複数段階の画像処理に応用します。
