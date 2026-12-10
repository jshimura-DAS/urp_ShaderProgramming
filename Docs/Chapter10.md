# Chapter10：ポストプロセスと Volume システム（モノクロ・ガウシアンブラー・川瀬式ブルーム）

この章は `URPシェーダープログラミングindex.md` の Chapter 10（ポストプロセス・ボリュームシステム）に対応します。Chapter 09 までの資産は使わず、新規の Universal 3D プロジェクトで、Render Graph の最小構成から組み立てます。Volume で後処理の値を外部から操作できるようにし、その値を Render Graph のフルスクリーンパスへ渡す仕組みを学びます。

> 本章の環境：Unity 6000.3.13f1、URP 17.3.0、Universal 3D テンプレート。Compatibility Mode は設定しません（Render Graph 既定のまま進めます）。

---

## 0. 事前準備

### 0.1 新規プロジェクトの作成

1. Unity Hub で **Universal 3D** テンプレートを選び、Unity 6000.3.13f1 で新規プロジェクト（例：`unityProject10`）を作成する
2. `Window > Package Manager` で `Universal RP` が 17.3.0 であることを確認する
3. サンプルシーンを開き、`Assets/Scenes/SampleScene.unity` として保存する

### 0.2 Render Graph が有効であることの確認

1. `Edit > Project Settings > Graphics` を開く
2. Render Graph の項目で **Compatibility Mode が無効**であることを確認する（Chapter 08 の `URP_COMPATIBILITY_MODE` は、この新規プロジェクトでは設定しない）
3. Console に `ScriptableRenderPass ... RecordRenderGraph` 関連の警告が出ていないことを確認する

### 0.3 HDR の確認

ブルームは明るい部分を強く扱うため、HDR の中間バッファが必要です。

1. `Edit > Project Settings > Graphics` を開き、**Default Render Pipeline** に設定されている `UniversalRenderPipelineAsset` を確認する
2. そのアセット右端の丸ボタン（オブジェクトピッカー）または Project 上で該当アセットを選択する
3. Inspector の Quality 項目で **HDR** にチェックが入っていることを確認する
   <img width="296" height="341" alt="image" src="https://github.com/user-attachments/assets/dd01ee66-401e-442c-98f2-1dd2c0b06787" />

5. 同じ Pipeline Asset の **Renderer List** から使用中の `UniversalRendererData` を開き、**Post-processing** が有効であることを確認する
<img width="303" height="352" alt="image" src="https://github.com/user-attachments/assets/a551d80c-02fc-416d-a961-b00625763f85" />


> 補足：新規 Universal 3D テンプレートでは、`Assets/Settings/` フォルダーや `PC_RPAsset` / `PC_Renderer` という名前が存在しない場合があります。**名前ではなく、Graphics で現在割り当てられているアセット**を基準に選択してください。

### 0.4 Global Volume の作成

1. Hierarchy で `3D Object` ではなく `Create > Volume > Global Volume` を選ぶ
2. 名前を `PostProcessVolume` に変更する
3. Inspector の **Profile** で `New` を押し、`PostProcessProfile10` という名前で保存する
4. **Is Global** が選択されていることを確認する
 <img width="502" height="162" alt="image" src="https://github.com/user-attachments/assets/d2612c34-eb10-4965-9af5-5172e2a054b6" />


> 注意：既定の `Global Volume` は、テンプレートに含まれる `DefaultVolumeProfile` を参照している場合があります。その場合は必ず新しい Profile を作成し、既存の Profile は編集しないでください。

---

## 1. 学習目標

- URP のポストプロセス段階（PostProcessing）の位置と、フレーム全体の中での役割を説明できる
- Volume フレームワーク（Volume、VolumeProfile、VolumeComponent、VolumeStack）の関係を説明できる
- 自作の `VolumeComponent` を作成し、Inspector から後処理のパラメータを操作できる
- Volume の値を Renderer Feature が読み取り、Render Graph のフルスクリーンパスへ渡せる
- 分離型ガウシアンブラーを、2 つのパスと中間テクスチャで実装できる
- 川瀬式ブルームの 4 段階（Prefilter、Downsample、Upsample、Composite）を説明し、実装できる

---

## 2. 前章からの接続

本章では Chapter 09 の `RenderGraphBlitUtil` や `WipePass` は使いません。依存を断つことで、本章だけで再現できる教材にします。その代わりに、次の Render Graph の最小構成を本章の中で書き直します。

| 要素 | 本章での内容 |
| :--- | :--- |
| 入力テクスチャの取得 | `UniversalResourceData.activeColorTexture` |
| 一時テクスチャの宣言 | `renderGraph.CreateTexture(desc)` |
| 読み書きの宣言 | `builder.UseTexture` / `builder.SetRenderAttachment` |
| フルスクリーン描画 | `Blitter.BlitTexture` |

Chapter 08 の輪郭線は新規プロジェクトには存在しないため、処理順序の説明は行いません。代わりに、**複数の後処理を Volume で重ねたときの順序**を第 3 章で扱います。

---

## 3. ポストプロセスの全体像

### 3.1 PostProcessing 段階の位置

Chapter 08 で示したフレームの流れのうち、本章が扱う範囲は次の部分です。

```mermaid
flowchart LR
    T["Transparent<br/>半透明物"] --> P["PostProcessing<br/>Volume で制御される後処理"]
    P --> F["Final Blit<br/>画面へ出力"]
```

Volume によって有効になる後処理は、Renderer Feature が挿入するパスとして実行されます。URP 標準の Bloom や Color Adjustments も、この段階で処理されます。

### 3.2 処理の順序と `RenderPassEvent`

本章の自作エフェクトは `RenderPassEvent.AfterRenderingPostProcessing` に挿入します。

| 挿入位置 | 用途 | 例 |
| :--- | :--- | :--- |
| `BeforeRenderingPostProcessing` | 画面の色を加工してから、標準の後処理に渡す | 本章の Grayscale、Blur、Bloom を標準後処理より前に置く場合 |
| `AfterRenderingPostProcessing` | 標準の後処理が終わった結果に重ねる | Chapter 09 のワイプ |

本章では、**Grayscale → Blur → Bloom** の順に 1 つの Renderer Feature 内で実行し、標準の後処理の前に挿入します。順序を変えると結果が変わるため、第 6 章で確認します。

### 3.3 HDR と LDR

| 種類 | 値の範囲 | 役割 |
| :--- | :--- | :--- |
| HDR | 1 を超える明るさを保持できる | ブルームで「光の強さ」を扱うために必要 |
| LDR | 0〜1 に丸められる | 最終的な画面出力 |

明るい部分（例：1.5）を HDR で保持しておけば、ブルームがその強さを判断できます。LDR のみだと、明るさは 1 で頭打ちになり、閾値抽出が正しく働きません。

Tonemapping は HDR の値を LDR に変換する処理で、通常は後処理の最後に行われます。本章のブルームは Tonemapping より前に加算するため、明るい光がにじむ見た目になります。

---

## 4. Volume システムの仕組み

### 4.1 4 つの構成要素

```mermaid
flowchart TD
    V["Volume<br/>シーン上の範囲（Global または Local）"] --> P["VolumeProfile<br/>設定の入れ物（アセット）"]
    P --> C["VolumeComponent<br/>1 つのエフェクト設定"]
    C --> PA["VolumeParameter<br/>個々の値（Intensity など）"]
```

| 要素 | 役割 |
| :--- | :--- |
| Volume | シーンに置くコンポーネント。どの範囲に効くかを決める |
| VolumeProfile | 複数の VolumeComponent をまとめた ScriptableObject |
| VolumeComponent | 1 つのエフェクト（例：Grayscale10Volume）の設定 |
| VolumeParameter | 個々の値。Inspector で Override（上書き）を指定できる |

### 4.2 Global と Local、Priority、Weight

| 項目 | 意味 |
| :--- | :--- |
| Is Global | チェックが入ると、カメラの位置に関係なくシーン全体に効く |
| Priority | 複数の Volume が重なるとき、値が大きいほど優先される |
| Blend Distance | Local Volume の境界で、効果が徐々に変化する距離 |
| Weight | 効果の強さ（0 で無効、1 で完全に有効） |

Local Volume は、Collider の形状（Box Collider など）に応じた範囲で効きます。カメラがその範囲に入ると効果が有効になり、出ると無効になります。

### 4.3 VolumeStack から値を取り出す

Renderer Feature 側では、現在のカメラに効いている値を次の方法で取り出します。

```csharp
var volumeStack = VolumeManager.instance.stack;
var grayscale = volumeStack.GetComponent<Grayscale10Volume>();
```

`GetComponent<T>()` は、有効な Volume の中から該当コンポーネントを探し、その値を返します。Override が未チェックの項目は、Profile の中で値があっても反映されません。

### 4.4 Volume が効かないときの切り分け

| 確認項目 | 内容 |
| :--- | :--- |
| Volume Layer Mask | カメラの **Volume Mask** に、Volume のレイヤーが含まれているか |
| Override | 対象の項目で Override のチェックが入っているか |
| Weight | 0 になっていないか |
| Priority | 他の Volume が上書きしていないか |

---

## 5. 自作 VolumeComponent の作成

### 5.1 最初の例：Grayscale10Volume

`Assets/ShaderProgramming/Chapter10/Grayscale10Volume.cs` を作成します。

```csharp
using System;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable, VolumeComponentMenu("Chapter10/Grayscale")]
public class Grayscale10Volume : VolumeComponent, IPostProcessComponent
{
    // 0 で無効、1 で完全にモノクロ
    public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);

    public bool IsActive() => intensity.value > 0f;

    // タイルベースの描画（モバイルの一部方式）に対応するかどうか
    public bool IsTileCompatible() => false;
}
```

#### 要点

- `VolumeComponent` を継承し、`IPostProcessComponent` を実装する
- `ClampedFloatParameter` は、最小値と最大値の範囲を Inspector で制限できる型
- `IsActive()` が `false` の間は、Renderer Feature 側でパスを省略できる（第 6 章で使用）
- `VolumeComponentMenu` で、`Add Override` のメニューに表示される位置を指定する

### 5.2 VolumeParameter の主な型

| 型 | 用途 | 例 |
| :--- | :--- | :--- |
| `FloatParameter` | 範囲制限のない実数 | 強さの倍率 |
| `ClampedFloatParameter` | 最小・最大を指定する実数 | Intensity（0〜1） |
| `IntParameter` / `ClampedIntParameter` | 整数 | ブラーの反復回数 |
| `ColorParameter` | 色 | ブルームの色味 |
| `BoolParameter` | 有効・無効 | 機能のオン・オフ |

### 5.3 Profile への追加

1. Hierarchy で `PostProcessVolume` を選択する
2. Inspector の **Profile** 欄に表示されているアセット（0.4 で `New` した Profile）を選択する
3. その Profile の Inspector で **Add Override** を押し、`Chapter10 > Grayscale` を選ぶ
4. `Intensity` のチェックを入れ、値を 1 にする
5. <img width="528" height="79" alt="image" src="https://github.com/user-attachments/assets/a602fe18-fa1c-401b-90ab-0ddd05764f43" />


> 補足：`PostProcessProfile10` は推奨名です。名前が異なる場合でも、**PostProcessVolume に割り当てられている Profile**が正しい編集対象です（`SampleSceneProfile` など別 Profile を編集しない）。

Override のチェックは、Profile 内の値を有効にするスイッチです。チェックを外すと、他の Volume の値が使われます。

---

## 6. Renderer Feature との連携の設計

### 6.1 Feature と Pass の役割

```mermaid
flowchart LR
    VS["VolumeStack<br/>現在の設定"] -->|RecordRenderGraph で読む| PASS["PostProcessPass<br/>パスの組み立て"]
    PASS --> RG["Render Graph<br/>Grayscale → Blur → Bloom"]
```

Volume の値は、`RecordRenderGraph` の中で取得します。`Create` で取得すると、Volume の変更がプレイ中に反映されないためです。

### 6.2 Feature の骨組み

第 7 章以降で、各エフェクトのパスを追加していきます。

> このコードは `PostProcessPass10` を参照しています。`PostProcessPass10` は次の 6.3 で作成するため、**6.2 と 6.3 の両方のファイルを作成してから** Unity に戻ってください。6.2 だけの状態では `CS0246: The type or namespace name 'PostProcessPass10' could not be found` が出ますが、6.3 を作成すれば解消します。

```csharp
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class PostProcessRendererFeature10 : ScriptableRendererFeature
{
    [System.Serializable]
    public class Settings
    {
        public Shader grayscaleShader;
        public Shader blurShader;
        public Shader bloomShader;
    }

    public Settings settings = new Settings();

    PostProcessPass10 _pass;

    public override void Create()
    {
        _pass = new PostProcessPass10(settings)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
        };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        // ゲームカメラだけに描画する（シーンビューでは実行しない）
        if (renderingData.cameraData.cameraType != CameraType.Game) return;
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing)
    {
        _pass?.Dispose();
    }
}
```

### 6.3 Pass の骨組み

`Assets/ShaderProgramming/Chapter10/PostProcessPass10.cs` を作成します。

```csharp
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class PostProcessPass10 : ScriptableRenderPass
{
    readonly PostProcessRendererFeature10.Settings _settings;
    Material _grayscaleMat, _blurMat, _bloomMat;

    public PostProcessPass10(PostProcessRendererFeature10.Settings settings)
    {
        _settings = settings;
        _grayscaleMat = CoreUtils.CreateEngineMaterial(settings.grayscaleShader);
        _blurMat = CoreUtils.CreateEngineMaterial(settings.blurShader);
        _bloomMat = CoreUtils.CreateEngineMaterial(settings.bloomShader);
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        // Volume の値は、ここで毎フレーム読み取る
        var stack = VolumeManager.instance.stack;
        var gray = stack.GetComponent<Grayscale10Volume>();

        UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
        TextureHandle source = resourceData.activeColorTexture;

        // 第 7 章以降で、各エフェクトのパスを順に追加する
    }

    public void Dispose()
    {
        CoreUtils.Destroy(_grayscaleMat);
        CoreUtils.Destroy(_blurMat);
        CoreUtils.Destroy(_bloomMat);
    }
}
```

> `CoreUtils.CreateEngineMaterial` は、Feature 側ではなく Pass のコンストラクタで作成しています。これは、Feature の `Create` が編集中にも呼ばれ、マテリアルの作成と破棄が重なるのを防ぐためです。

### 6.4 Renderer Data への登録

1. `Assets/Settings/PC_Renderer.asset` を選択する（新規プロジェクトでは `PC_Renderer` の名前が異なる場合があるので、`Universal Renderer` 系の Data を選ぶ）
2. **Add Renderer Feature** から `PostProcessRendererFeature10` を追加する
3. 追加された項目で、3 つのシェーダー（後の章で作成）を割り当てる

### 6.5 処理の順序の確認

同じ Feature 内で、次の順序でパスを積みます。

```mermaid
flowchart LR
    A["入力<br/>activeColorTexture"] --> G["Grayscale"]
    G --> B["Blur"]
    B --> BL["Bloom"]
    BL --> O["出力<br/>activeColorTexture"]
```

- **Grayscale を先にすると**、ブラーとブルームは色のついた明るさを扱える。
- **Bloom を先にすると**、ブルームの光がモノクロ化されず、色味を残した光になる。
- 順序を変えると結果が変わるため、第 10 章の実習で比較する。

---

## 7. 実装①：モノクロ（Grayscale）

### 7.1 輝度の計算

人間の目は緑に敏感なため、単純な平均ではなく重みを付けた輝度を使います（BT.709 の係数）。

```hlsl
float luma = dot(color.rgb, float3(0.2126, 0.7152, 0.0722));
```

### 7.2 シェーダー `Grayscale10.shader`

`Assets/ShaderProgramming/Chapter10/Grayscale10.shader` を作成します。

```shaderlab
Shader "ShaderProgramming/Chapter10/Grayscale10"
{
	Properties
	{
		_Intensity ("Intensity", Range(0,1)) = 1
	}

	SubShader
	{
		Tags { "RenderPipeline"="UniversalPipeline" }
		Cull Off
		ZWrite Off
		ZTest Always

		Pass
		{
			Name "Grayscale"

			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag

			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

			float _Intensity;

			half4 Frag(Varyings input) : SV_Target
			{
				half3 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
				half luma = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
				half3 gray = half3(luma, luma, luma);
				return half4(lerp(color, gray, _Intensity), 1.0h);
			}
			ENDHLSL
		}
	}
}
```

#### 要点

- `Blit.hlsl` は、フルスクリーン三角形の頂点シェーダー `Vert` と `_BlitTexture` を提供する
- `Blit.hlsl` は `TEXTURE2D_X` などのマクロを `Core.hlsl` に依存するため、必ず `Core.hlsl` を先に include する（順序を逆にすると `unrecognized identifier 'TEXTURE2D_X'` のシェーダーエラーになり、描画が行われず画面が黒くなる）
- `lerp` により、Intensity が 0 のときは元の色、1 のときは完全なモノクロになる
- `_Intensity` はマテリアルのプロパティではなく、Pass が毎フレーム `SetFloat` で渡す（7.3）

### 7.3 Pass への Render Graph の組み込み

`PostProcessPass10.RecordRenderGraph` に、次のコードを追加します。

```csharp
// --- Grayscale パス ---
if (gray.IsActive())
{
    TextureHandle temp = CreateTempLike(renderGraph, source, "_GrayTemp");

    using (var builder = renderGraph.AddRasterRenderPass<PassData>("Grayscale10", out var passData))
    {
        passData.source = source;
        passData.material = _grayscaleMat;
        passData.intensity = gray.intensity.value;

        builder.UseTexture(source);
        builder.SetRenderAttachment(temp, 0);
        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            data.material.SetFloat("_Intensity", data.intensity);
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, 0);
        });
    }

    CopyBack(renderGraph, temp, source, "Grayscale10 Copy");
}
```

`PassData` と補助関数は、次の形で `PostProcessPass10` に定義します。

```csharp
class PassData
{
    public TextureHandle source;
    public Material material;
    public float intensity;
    public float radius;
    public int iterations;
}

static TextureHandle CreateTempLike(RenderGraph renderGraph, TextureHandle src, string name)
{
    TextureDesc desc = renderGraph.GetTextureDesc(src);
    desc.name = name;
    desc.clearBuffer = false;
    desc.depthBufferBits = DepthBits.None;
    return renderGraph.CreateTexture(desc);
}

static void CopyBack(RenderGraph renderGraph, TextureHandle from, TextureHandle to, string passName)
{
    using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var passData))
    {
        passData.source = from;
        builder.UseTexture(from);
        builder.SetRenderAttachment(to, 0);
        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), 0f, false);
        });
    }
}
```

> `SetRenderFunc` の中では、Volume の値を直接読みません。Record 時に `passData` へ値を入れ、Execute で使います。これは第 3 章の Render Graph の記録と実行の分離に沿った書き方です。

### 7.4 確認

1. Scene ビューで `PostProcessVolume` の `Intensity` を 0 → 1 に動かし、Game ビューの色が徐々に灰色になることを確認する
2. `Intensity` の Override のチェックを外し、効果が消えることを確認する
3. Render Graph Viewer で `Grayscale10` と `Grayscale10 Copy` が表示されていることを確認する

### 7.5 参考：Shader Graph 版（任意課題）

Grayscale は、Shader Graph の **Full Screen Pass Renderer Feature** で同じ見た目を作れます。ノードの流れを下図に示します（図は参考です。手順は省略します）。

![Shader Graph 版 Grayscale のノード構成](images/chapter10_shadergraph_grayscale.svg)

| 比較項目 | HLSL 版（本編） | Shader Graph 版（参考） |
| :--- | :--- | :--- |
| 作り方 | テキストで書く | ノードを接続する |
| Volume の値 | C# から `SetFloat` で渡す | Exposed プロパティに、同じ名前で渡す |
| 中間テクスチャ | Render Graph で明示的に確保 | Full Screen Pass が管理 |
| 向いている課題 | 複数パスの組み立てを学ぶ | 1 パスの見た目を試す |

---

## 8. 実装②：ガウシアンブラー（分離型）

### 8.1 原理

2 次元のガウシアンブラーは、水平方向と垂直方向の 2 つの 1 次元ブラーに分けて計算できます。

- 2 次元で計算すると、5×5 の場合は 25 回のサンプリング
- 分離すると、水平 5 回 + 垂直 5 回の計 10 回で、結果はほぼ同じ

```mermaid
flowchart LR
    I["入力"] --> H["水平ブラー<br/>（1 回目のパス）"]
    H --> T["中間テクスチャ"]
    T --> V["垂直ブラー<br/>（2 回目のパス）"]
    V --> O["出力"]
```

### 8.2 重みの考え方

ガウス重みは、中心に近いほど大きく、離れるほど小さい値です。5 タップの例を示します。

| 位置 | -2 | -1 | 0 | +1 | +2 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| 重み | 0.0625 | 0.25 | 0.375 | 0.25 | 0.0625 |

重みの合計は 1 になるように正規化します。値は二項係数（1, 4, 6, 4, 1）から作ります。

### 8.3 シェーダー `Blur10.shader`

`Assets/ShaderProgramming/Chapter10/Blur10.shader` を作成します。1 枚のシェーダーで、水平・垂直を Pass で切り替えます。

```shaderlab
Shader "ShaderProgramming/Chapter10/Blur10"
{
	Properties
	{
		_Radius ("Radius", Float) = 1
	}

	SubShader
	{
		Tags { "RenderPipeline"="UniversalPipeline" }
		Cull Off
		ZWrite Off
		ZTest Always

		// Pass 0：水平方向
		Pass
		{
			Name "BlurHorizontal"
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment FragH
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

			float _Radius;

			half4 FragH(Varyings input) : SV_Target
			{
				return Gauss5(input.texcoord, float2(_BlitTexture_TexelSize.x * _Radius, 0));
			}
			ENDHLSL
		}

		// Pass 1：垂直方向
		Pass
		{
			Name "BlurVertical"
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment FragV
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

			float _Radius;

			half4 FragV(Varyings input) : SV_Target
			{
				return Gauss5(input.texcoord, float2(0, _BlitTexture_TexelSize.y * _Radius));
			}
			ENDHLSL
		}
	}
}
```

`Gauss5` は、同じ Shader 内に定義します。Pass をまたいで共有するため、`HLSLINCLUDE` にまとめます。

```hlsl
HLSLINCLUDE
half4 Gauss5(float2 uv, float2 step)
{
    half4 c = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv - 2 * step) * 0.0625h;
    c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv - 1 * step) * 0.25h;
    c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv)            * 0.375h;
    c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + 1 * step) * 0.25h;
    c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + 2 * step) * 0.0625h;
    return c;
}
ENDHLSL
```

> `HLSLINCLUDE` は、`HLSLPROGRAM` の前に置くと、すべての Pass で同じ関数や変数を使えます。`_BlitTexture_TexelSize` は `Blit.hlsl` が提供する、1 ピクセルの大きさです。

### 8.4 Volume パラメータの追加

`Assets/ShaderProgramming/Chapter10/Blur10Volume.cs`

```csharp
using System;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable, VolumeComponentMenu("Chapter10/Blur")]
public class Blur10Volume : VolumeComponent, IPostProcessComponent
{
    // 0 で無効
    public ClampedFloatParameter radius = new ClampedFloatParameter(0f, 0f, 5f);

    // ブラーを繰り返す回数（1〜4）
    public ClampedIntParameter iterations = new ClampedIntParameter(1, 1, 4);

    public bool IsActive() => radius.value > 0f;
    public bool IsTileCompatible() => false;
}
```

### 8.5 Render Graph での 2 パス宣言

`PostProcessPass10.RecordRenderGraph` に、次のコードを追加します（Grayscale の後）。

```csharp
// --- Blur パス（水平 → 垂直、iterations 回繰り返す） ---
var blur = stack.GetComponent<Blur10Volume>();
if (blur.IsActive())
{
    TextureHandle current = source;

    for (int i = 0; i < blur.iterations.value; i++)
    {
        TextureHandle tempH = CreateTempLike(renderGraph, source, $"_BlurH{i}");
        TextureHandle tempV = CreateTempLike(renderGraph, source, $"_BlurV{i}");

        AddBlurPass(renderGraph, current, tempH, _blurMat, 0, blur.radius.value, $"Blur10 H{i}");
        AddBlurPass(renderGraph, tempH, tempV, _blurMat, 1, blur.radius.value, $"Blur10 V{i}");

        current = tempV;
    }

    CopyBack(renderGraph, current, source, "Blur10 Copy");
}
```

ブラーの 1 パスを補助関数にまとめます。

```csharp
static void AddBlurPass(RenderGraph renderGraph, TextureHandle src, TextureHandle dst,
                        Material mat, int passIndex, float radius, string passName)
{
    using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var passData))
    {
        passData.source = src;
        passData.material = mat;
        passData.radius = radius;

        builder.UseTexture(src);
        builder.SetRenderAttachment(dst, 0);
        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            data.material.SetFloat("_Radius", data.radius);
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, passIndex);
        });
    }
}
```

#### 要点

- 水平と垂直で、読み取る中間テクスチャが変わる。これが読み書きの宣言（`UseTexture`）の依存関係になる
- `Iterations` を増やすと、中間テクスチャが段数ぶん増える。Render Graph が寿命を管理するため、解放処理は書かない
- 解像度を半分にして処理を軽くする方法は、第 9 章のブルームの縮小段で扱う

### 8.6 確認

1. `PostProcessVolume` に `Blur10Volume` を Add Override し、`Radius` を 0 → 3 へ動かす
2. `Iterations` を 1 → 4 に変え、ぼけの広がり方の違いを見る
3. Render Graph Viewer で `_BlurH*` と `_BlurV*` が生成され、読み書きが交互になっていることを確認する

---

## 9. 実装③：川瀬式ブルーム

### 9.1 原理

川瀬式ブルームは、川瀬正樹の手法（ゲーム向けの高速なブラーの近似）に基づきます。大きなガウシアンを直接かける代わりに、解像度を段階的に縮小したバッファで、少ないサンプル数でぼかし、最後に拡大して加算します。

```mermaid
flowchart LR
    A["Prefilter<br/>明るい部分を抽出"] --> D1["Downsample 1<br/>1/2"]
    D1 --> D2["Downsample 2<br/>1/4"]
    D2 --> D3["Downsample 3<br/>1/8"]
    D3 --> D4["Downsample 4<br/>1/16"]
    D4 --> U3["Upsample 3<br/>1/8 へ加算"]
    D3 -.-> U3
    U3 --> U2["Upsample 2<br/>1/4 へ加算"]
    D2 -.-> U2
    U2 --> U1["Upsample 1<br/>1/2 へ加算"]
    D1 -.-> U1
    U1 --> C["Composite<br/>元画像へ加算"]
```

点線は、各段の縮小バッファを上段の拡大時に再利用する関係です。

### 9.2 4 段階の役割

| 段階 | 処理 | 役割 |
| :--- | :--- | :--- |
| Prefilter | 輝度が閾値を超える部分を抽出する | 明るい光だけをにじませる |
| Downsample | 半分の解像度へ、4 点の平均で縮小する | 少ないサンプルで広くぼかす |
| Upsample | 小さい段から大きい段へ、隣と合成して拡大する | 段ごとのぼけを積み重ねる |
| Composite | 元画像へ、Intensity を掛けて加算する | 光のにじみを画面に戻す |

### 9.3 Volume パラメータ

`Assets/ShaderProgramming/Chapter10/Bloom10Volume.cs`

```csharp
using System;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable, VolumeComponentMenu("Chapter10/Bloom")]
public class Bloom10Volume : VolumeComponent, IPostProcessComponent
{
    // 0 で無効
    public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 2f);

    // この輝度を超える部分がにじむ（HDR の値を使う）
    public ClampedFloatParameter threshold = new ClampedFloatParameter(1.0f, 0f, 5f);

    // 閾値の境目をなめらかにする幅（0 で硬い境界）
    public ClampedFloatParameter knee = new ClampedFloatParameter(0.5f, 0f, 1f);

    public bool IsActive() => intensity.value > 0f;
    public bool IsTileCompatible() => false;
}
```

### 9.4 シェーダー `Bloom10.shader`

`Assets/ShaderProgramming/Chapter10/Bloom10.shader` を作成します。4 つの Pass を持たせ、段階ごとに切り替えます。

```shaderlab
Shader "ShaderProgramming/Chapter10/Bloom10"
{
	Properties
	{
		_Threshold ("Threshold", Float) = 1
		_Knee ("Knee", Float) = 0.5
		_Intensity ("Intensity", Float) = 1
	}

	SubShader
	{
		Tags { "RenderPipeline"="UniversalPipeline" }
		Cull Off
		ZWrite Off
		ZTest Always

		HLSLINCLUDE
		#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
		#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

		float _Threshold;
		float _Knee;
		float _Intensity;

		// 輝度（BT.709）
		half Luma(half3 c) { return dot(c, half3(0.2126h, 0.7152h, 0.0722h)); }

		// 1 段目：閾値を超える部分だけを取り出す（ソフトニー付き）
		half3 Prefilter(half3 c)
		{
			half luma = Luma(c);
			half soft = clamp(luma - _Threshold + _Knee, 0, 2 * _Knee);
			soft = soft * soft / (4 * _Knee + 1e-4h);
			half contribution = max(soft, luma - _Threshold) / max(luma, 1e-4h);
			return c * saturate(contribution);
		}

		// 4 点平均による縮小（隣接 4 ピクセルの中間点を読む）
		half3 Downsample4(float2 uv, float2 texel)
		{
			half3 c = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + texel * float2(-1, -1)).rgb;
			c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + texel * float2( 1, -1)).rgb;
			c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + texel * float2(-1,  1)).rgb;
			c += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + texel * float2( 1,  1)).rgb;
			return c * 0.25h;
		}
		ENDHLSL

		// Pass 0：Prefilter
		Pass
		{
			Name "Prefilter"
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			half4 Frag(Varyings input) : SV_Target
			{
				half3 c = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
				return half4(Prefilter(c), 1);
			}
			ENDHLSL
		}

		// Pass 1：Downsample（半分の解像度へ）
		Pass
		{
			Name "Downsample"
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			half4 Frag(Varyings input) : SV_Target
			{
				return half4(Downsample4(input.texcoord, _BlitTexture_TexelSize.xy * 0.5), 1);
			}
			ENDHLSL
		}

		// Pass 2：Upsample（小さい段を拡大し、大きい段と加算する）
		Pass
		{
			Name "Upsample"
			Blend One One
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			half4 Frag(Varyings input) : SV_Target
			{
				half3 c = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
				return half4(c, 1);
			}
			ENDHLSL
		}

		// Pass 3：Composite（元画像に Intensity を掛けて加算する）
		Pass
		{
			Name "Composite"
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			TEXTURE2D_X(_BloomTex);
			SAMPLER(sampler_BloomTex);

			half4 Frag(Varyings input) : SV_Target
			{
				half3 src = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
				half3 bloom = SAMPLE_TEXTURE2D(_BloomTex, sampler_BloomTex, input.texcoord).rgb;
				return half4(src + bloom * _Intensity, 1);
			}
			ENDHLSL
		}
	}
}
```

#### 要点

- **Prefilter**：`knee` で閾値付近を滑らかに扱う。硬い境界だと、閾値の境目で線が見えるため
- **Downsample**：4 点の中間を読むことで、1 段あたりのぼけを広げる
- **Upsample**：`Blend One One` で加算する。小さい段の結果を、大きい段に足し込む
- **Composite**：元画像に加算し、Intensity で強さを決める

> `Upsample` の拡大は、GPU の線形補間サンプラーに任せています。`Blend One One` は、既存の画素に値を加算するための指定です。

### 9.5 Render Graph での組み立て

段数を 4 段に固定します。`PostProcessPass10.RecordRenderGraph` に次のコードを追加します（Blur の後）。

```csharp
var bloom = stack.GetComponent<Bloom10Volume>();
if (bloom.IsActive())
{
    const int Levels = 4;

    // 縮小チェーン（1/2, 1/4, 1/8, 1/16）と、Prefilter の結果
    var down = new TextureHandle[Levels];
    TextureHandle prefiltered = CreateTempLike(renderGraph, source, "_BloomPre");
    AddBloomPass(renderGraph, source, prefiltered, _bloomMat, 0,
                 bloom.threshold.value, bloom.knee.value, 0, "Bloom10 Prefilter");

    TextureHandle prev = prefiltered;
    for (int i = 0; i < Levels; i++)
    {
        down[i] = CreateHalfTexture(renderGraph, source, i + 1, $"_BloomDown{i}");
        AddBloomPass(renderGraph, prev, down[i], _bloomMat, 1, 0, 0, 0, $"Bloom10 Down{i}");
        prev = down[i];
    }

    // 拡大：最も小さい段から、ひとつ大きい段へ加算していく
    TextureHandle up = down[Levels - 1];
    for (int i = Levels - 2; i >= 0; i--)
    {
        TextureHandle target = down[i];
        AddBloomPass(renderGraph, up, target, _bloomMat, 2, 0, 0, 0, $"Bloom10 Up{i}");
        up = target;
    }

    // 合成：元画像へ加算して、結果を source に戻す
    TextureHandle composed = CreateTempLike(renderGraph, source, "_BloomOut");
    AddCompositePass(renderGraph, source, down[0], composed, _bloomMat, bloom.intensity.value);
    CopyBack(renderGraph, composed, source, "Bloom10 Copy");
}
```

段ごとの解像度を作る補助関数と、Composite の補助関数を追加します。

```csharp
// 元の解像度を 1/divisor にしたテクスチャを作る
static TextureHandle CreateHalfTexture(RenderGraph renderGraph, TextureHandle src, int shift, string name)
{
    TextureDesc desc = renderGraph.GetTextureDesc(src);
    desc.width = Mathf.Max(1, desc.width >> shift);
    desc.height = Mathf.Max(1, desc.height >> shift);
    desc.name = name;
    desc.clearBuffer = false;
    desc.depthBufferBits = DepthBits.None;
    return renderGraph.CreateTexture(desc);
}

static void AddBloomPass(RenderGraph renderGraph, TextureHandle src, TextureHandle dst,
                         Material mat, int passIndex, float threshold, float knee,
                         float unused, string passName)
{
    using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var passData))
    {
        passData.source = src;
        passData.material = mat;
        passData.radius = threshold;   // 閾値の受け渡しに流用する（第 9 章の簡略化）
        passData.intensity = knee;

        builder.UseTexture(src);
        builder.SetRenderAttachment(dst, 0);
        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            data.material.SetFloat("_Threshold", data.radius);
            data.material.SetFloat("_Knee", data.intensity);
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, passIndex);
        });
    }
}

static void AddCompositePass(RenderGraph renderGraph, TextureHandle src, TextureHandle bloom,
                             TextureHandle dst, Material mat, float intensity)
{
    using (var builder = renderGraph.AddRasterRenderPass<PassData>("Bloom10 Composite", out var passData))
    {
        passData.source = src;
        passData.material = mat;
        passData.intensity = intensity;

        builder.UseTexture(src);
        builder.UseTexture(bloom);
        builder.SetRenderAttachment(dst, 0);
        builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
        {
            data.material.SetFloat("_Intensity", data.intensity);
            data.material.SetTexture("_BloomTex", bloom);
            Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1, 1, 0, 0), data.material, 3);
        });
    }
}
```

> 教材の簡略化として、`AddBloomPass` は閾値と Knee を `PassData` の既存フィールドに流用しています。実制作では、フィールドの意味ごとに分けてください。

#### 注意点

- `Upsample` の結果を次の段に加算するには、`target` の内容を先にクリアせず、Pass の `Blend One One` で足し込む必要がある。Render Graph の `desc.clearBuffer` は `false` のまま使う
- 解像度が 1 未満にならないよう `Mathf.Max(1, ...)` で下限を置いている

### 9.6 川瀬式と URP 標準 Bloom の比較

| 比較項目 | 川瀬式（本章） | URP 標準 Bloom |
| :--- | :--- | :--- |
| 段数 | 固定 4 段 | 内部で決まる |
| 中間テクスチャ | 段数に応じて多い | 内部で最適化される |
| 学べること | 段階の組み立て方 | 既製品の使い方 |
| 見た目の傾向 | 広く柔らかいにじみ | 設定で調整する標準的な光 |

Frame Debugger で、`Bloom10 Down0` から `Bloom10 Down3` までの処理時間を、Profiler の `ProfilingScope` で比べます。段数を増やすと、負荷と見た目のにじみの広さが増えることを確認します。

---

## 10. 実習手順

1. `PostProcessProfile10` に `Grayscale10Volume` を追加し、Intensity を 1 にする。効果の有無を Override で切り替える
2. `Blur10Volume` を追加し、Radius を 0 → 3 に変えて、Iterations を 1 と 4 で比べる
3. `Bloom10Volume` を追加し、Threshold を 0.5 と 1.5 で比べる。明るい光源（Emission の強い Cube など）を置くと違いが分かりやすい
4. 3 つを同時に有効にし、Grayscale を先に入れた場合と、Bloom を先に入れた場合の順序の違いを観察する（第 6 章 6.5 の順序は、`PostProcessPass10` 内の記述順を入れ替えて確認する）
5. 課題：Local Volume を置き、Box Collider の範囲にカメラが入ったときだけブラーがかかる演出を作る。Blend Distance を 0 と 2 で比べる

---

## 11. トラブルシューティング

| 症状 | 原因と対処 |
| :--- | :--- |
| Volume の効果が出ない | Override のチェックが外れている、Weight が 0、カメラの **Volume Mask** に Volume のレイヤーが含まれていない |
| 効果が Scene ビューでしか見えない | `AddRenderPasses` で `CameraType.Game` 以外を除外しているため、Game ビューで確認する |
| ブルームが出ない、または黒い | HDR が無効（0.3 参照）。Threshold が高すぎて、明るい部分が閾値を超えていない |
| ブルームが白く飛ぶ | Intensity が大きすぎる。Threshold を上げるか、Intensity を下げる |
| 縞模様やずれが見える | 中間テクスチャの解像度が元と合っていない。`CreateHalfTexture` の shift 量を確認する |
| `RecordRenderGraph` の警告が出る | Compatibility Mode が有効になっている。Graphics 設定で無効に戻す |
| 1 フレーム目だけ効果が違う | `CopyBack` の読み書き順が入れ替わっている。Render Graph Viewer で依存を確認する |
| エラー：`ClampedIntParameter` が見つからない | `using UnityEngine.Rendering;` の記述を確認する |

---

## 12. まとめ・次章への接続

- Volume は、後処理のパラメータを Inspector から操作できるようにする仕組みであり、`VolumeComponent` と `VolumeParameter` で値を定義する
- Renderer Feature は `RecordRenderGraph` の中で Volume の値を読み、Render Graph のパスへ渡す。値は Record 時に確保し、Execute で使う
- 分離型ガウシアンブラーは、2 パスと中間テクスチャで 2 次元のぼけを少ない計算で作る
- 川瀬式ブルームは、閾値抽出、縮小、拡大加算、合成の 4 段階で、広いにじみを軽く作る
- Volume による「パラメータの外部化」と、Render Graph による「パスの組み立て」を組み合わせることで、後処理を柔軟に設計できる

次章では、本章で扱った深度・HDR の中間バッファを、G-Buffer（Chapter 11）の仕組みに広げます。ディファードレンダリングでは、ここで使った Render Graph の読み書きの宣言が、複数の出力先（MRT）へ拡張されます。
