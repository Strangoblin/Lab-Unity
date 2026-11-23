# TransparentFeature

`PC_Renderer` 的透明资源入口。对 Base Game 和 Scene View 相机按配置输出颜色、相机空间玻璃和光空间透射资源。RBR 和其他效果独立决定怎么使用这些资源，正常的透明颜色绘制由 URP 完成。

| 开关 | 渲染时机 | 资源 |
|---|---|---|
| `Capture Color` | `BeforeRenderingTransparents` | [TransparentColor](../TransparentColor/README.md) 的 HDR 快照 |
| `Capture Shadow` | 默认 `BeforeRenderingOpaques` | [TransparentShadow](../TransparentShadow/README.md) 的光空间深度和透射 |
| `Capture View` | `BeforeRenderingTransparents` | [TransparentDepth](../TransparentDepth/README.md) 的最近可见玻璃深度和透射 |

资源句柄仅对本次相机 RenderGraph 有效。自定义消费 Pass 通过其对应模块取得句柄并声明 `UseTexture(..., AccessFlags.Read)`。不透明地面材质沿用光空间全局采样。所有生产 Pass 都独立于场景颜色和深度的写入。
