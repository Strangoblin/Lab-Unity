# TransparentColor

相机空间的透明渲染公共模块，提供透明绘制前的 HDR 场景颜色和透明覆盖的 RendererList。`PC_Renderer` 由 `TransparentFeature` 为 Base Game 与 Scene View 相机安排快照。

## HDR 颜色

- Pass 在 `BeforeRenderingTransparents` 保存天空和不透明场景颜色。快照保留颜色格式、尺寸与 XR 布局，使用单采样纹理。MaskRBR 通过 Renderer 上启用了颜色输出的 `TransparentFeature` 获取快照。
- 同一相机的 RenderGraph 通过 `ContextItem` 复用首个快照。消费者用 `GetBeforeTransparentsColor(frameData)` 取得本次渲染的句柄，检查有效性并声明 `UseTexture(handle, AccessFlags.Read)`。Shader 通过 `_TransparentColorBeforeTexture` 采样。
- 需要透明混合结果的消费者，在透明绘制完毕后读取该阶段的相机颜色。MaskRBR 通过自己的 Pass 事件选择此时点。

## 透明覆盖

`CreateCoverageRendererList` 对指定层与 Renderer 的透明层取交集，使用当前相机的剔除结果与透明排序。调用方提供覆盖材质的 Pass、读取的相机深度和最终通道布局。`ScreenMaskRenderer` 把选中透明与全部透明覆盖写进已有遮罩，MaskRBR 接着按 `Sky`、`Objects` 或 `SkyAndObjects` 解读这些通道。

相机空间玻璃深度和透射率由 [TransparentDepth](../TransparentDepth/README.md) 提供。光空间透明透射见 [TransparentShadow](../TransparentShadow/README.md)。
