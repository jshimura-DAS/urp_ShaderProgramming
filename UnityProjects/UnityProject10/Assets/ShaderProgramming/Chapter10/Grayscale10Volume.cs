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