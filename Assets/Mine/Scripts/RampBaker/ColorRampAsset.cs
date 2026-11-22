// ════════════════════════════════════════════════════════════
//  ColorRampAsset — 色带源数据（仿 Blender ColorRamp 节点）
//
//  保存任意数量 stop（颜色 + 0-1 位置）与插值设置；RampBaker 将其
//  烘焙为 width×1 的线性色带纹理。纹理是派生数据，本资产是唯一真相。
// ════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.RampBaker
{
    /// <summary>相邻 stop 之间的位置插值方式。</summary>
    public enum RampInterpolation
    {
        Linear,
        Constant,
        Ease
    }

    /// <summary>相邻 stop 之间的颜色路径。</summary>
    public enum RampColorMode
    {
        LinearRGB,
        SrgbHSV,
        Spiral
    }

    /// <summary>色带上的一个色标。</summary>
    [Serializable]
    public struct RampStop
    {
        [ColorUsage(true, true)] public Color color;
        [Range(0f, 1f)] public float position;
    }

    /// <summary>
    /// 色带源数据：任意数量的色标 + 插值 / 颜色模式 + 输出分辨率。
    /// 由 RampBaker 烘焙为 1D 纹理，本资产不持有烘焙结果。
    /// </summary>
    [CreateAssetMenu(fileName = "ColorRamp", menuName = "Mine/Color Ramp")]
    public sealed class ColorRampAsset : ScriptableObject
    {
        // ── 色标 ─────────────────────────────────────────────
        [Header("Stops")]
        [SerializeField] private List<RampStop> _stops = new List<RampStop>
        {
            new RampStop { color = Color.black, position = 0f },
            new RampStop { color = Color.white, position = 1f }
        };

        // ── 插值 ─────────────────────────────────────────────
        [Header("Interpolation")]
        [SerializeField] private RampInterpolation _interpolation = RampInterpolation.Linear;
        [SerializeField] private RampColorMode _colorMode = RampColorMode.LinearRGB;

        [Header("Spiral")]
        [SerializeField] private float _arcDirection = 1f;
        [SerializeField, Range(0f, 4f)] private float _arcTurns = 0f;

        // ── 输出 ─────────────────────────────────────────────
        [Header("Output")]
        [SerializeField, Range(16, 1024)] private int _resolution = 256;

        public List<RampStop> Stops => _stops;

        public RampInterpolation Interpolation
        {
            get => _interpolation;
            set => _interpolation = value;
        }

        public RampColorMode ColorMode
        {
            get => _colorMode;
            set => _colorMode = value;
        }

        public float ArcDirection
        {
            get => _arcDirection;
            set => _arcDirection = value;
        }

        public float ArcTurns
        {
            get => _arcTurns;
            set => _arcTurns = Mathf.Max(0f, value);
        }

        public int Resolution
        {
            get => _resolution;
            set => _resolution = Mathf.Clamp(value, 16, 1024);
        }
    }
}
