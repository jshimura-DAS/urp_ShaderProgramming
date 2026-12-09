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
