# 双平面投影与纹理采样

- [ProjectionFunction.hlsl](../../../Assets/Mine/Special/HLSL/CustomProcessor/ProjectionFunction.hlsl) 增加 `MidCostBiplanarProjectionTex`。按世界法线绝对分量选最大的两轴，各自采样后混合。次轴在 `length(normalWS) / sqrt(3)` 以下淡出。稳定选轴后，次轴权重为零时使用主轴值。沿用现有 `sharpness`、`scale`、UV 分量和轴向翻转。
- 三个贴图入口通过 `SampleGrad` 采样。先求缩放后世界坐标的梯度，再按各像素选择的轴投影梯度，避免相邻像素切换投影平面时把坐标跳变传入 mip 计算。低档保留原有舍入权重和单次采样。
- [SSO.shader](../../../Assets/Mine/Shaders/PostProcess/SSO/SSO.shader) 先通过 `CustomProcessor.hlsl` 展开投影库，后置宏覆盖原本未生效。移除覆盖后 Hard / Soft 继续投影采样 `_BlitTexture`，`ShadowLine` 仍是未接入的程序条纹函数。
- Unity Metal 读回通过 12 组双采样探针，覆盖正负轴、两路混合、次轴换面和退化法线。三个贴图入口分别读回 mip 0 和 mip 2。SSO 使用 DDXY 时的 Hard / Soft 轮廓 Pass 通过编译。独立 SPIR-V 编译确认三个入口分别发出 1 / 2 / 3 条显式梯度采样指令。未验证实际 SSO 场景画面或性能。
- SSO 的两个片元入口恢复眼索引，合成按 `TEXTURE2D_X` 读取，Hard / Soft 用共享 UV 和权重计算显式梯度，XR 路径按当前眼索引读取数组层。Unity 编译通过 Metal 普通 34 项、Metal 实例化 34 项、GLES3 Multiview 17 项，预处理确认普通路径使用 2D 资源，两种 XR 路径都按眼读取。Vulkan 探针在 SSO、MaskBlur 和 URP 自带 Blit 均因 `Compiler reported top-level params outside of cbuffers` 无法完成。未在 XR 设备运行。
