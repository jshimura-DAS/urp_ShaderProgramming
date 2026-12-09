using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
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

        Debug.Log($"Pass Record: gray.active={gray.IsActive()}, intensity={gray.intensity.value}");

        UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
        TextureHandle source = resourceData.activeColorTexture;

        // 第 7 章以降で、各エフェクトのパスを順に追加する
        // --- Grayscale パス ---
        if (gray.IsActive())
        {
            TextureHandle temp = CreateTempLike(renderGraph, source, "_GrayTemp");

            _grayscaleMat.SetFloat("_Intensity", gray.intensity.value);
            renderGraph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, temp, _grayscaleMat, 0), "Grayscale10");

            CopyBack(renderGraph, temp, source, "Grayscale10 Copy");
        }


    }

    public void Dispose()
    {
        CoreUtils.Destroy(_grayscaleMat);
        CoreUtils.Destroy(_blurMat);
        CoreUtils.Destroy(_bloomMat);
    }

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
        renderGraph.AddCopyPass(from, to, passName);
    }
}