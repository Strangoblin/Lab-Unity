# Neural Transparent T4.5：透明投影三项管线缺口补齐（隔离对照）

## 目标与隔离边界

- 保持 100% 隔离于 `Assets/Mine/Neural/Neural Transparent/`（不改动 `PC_Renderer.asset`、`Assets/Mine/Special/**`、`Assets/Mine/Neural/Neural Opaque/**` 或项目既有场景）。
- 在独立 PreviewScene 中模拟补齐 T4 记录的全部三项管线信息缺口，量化验证投影与焦散改善幅度：
  1. **缺口 1**：`_TransparentShadowDepthTexture` 由 `R16F` 升级为 `RG16F`（`R=zFront, G=1-zBack`，单次 `BlendOp Min` 兼容 D3D12/Metal，零新增 RT）。
  2. **缺口 2**：新增光空间 Compute 双面色散折射前向 Splat（[CausticSplatT45.compute](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/CausticSplatT45.compute)）+ 神经焦散滤波器（[T45CausticWeights.hlsl](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/T45CausticWeights.hlsl)，`16→24→24→4` SiLU，1,108 参数 / 2,216 B），消费光空间接收面深度适配任意 3D 接收高度。
  3. **缺口 3**：采用光空间正交阴影视锥独立剔除投射体，替代主相机物体剔除。

## 关键实现与踩坑记录

1. **能量守恒总辐照度 Splat 消除轮廓亮环**：初版仅将折射光线写入 `128²` 焦散图，在接收端用 `512²` 掩码拼 `(1 - mC) + s0`，导致轮廓外侧 1 像素出现直射光与双线性溢出直透光重复累加（肥皂泡异常亮边）。改为在 `CSSplatCaustics` 中将无遮挡直射光（`1.0`）与折射透射光（`T_rgb`）统一 Splat 为严格能量守恒的总辐照度图，并对 `lensPower < 0.02` 的非透镜薄膜直接输出 512² 清晰直透后彻底消除重影（`causticRt` 实测均值 `0.9534`、峰值 `5.922×`）。
2. **Compute Shader 采样器重复声明排查**：`Core.hlsl`（`GlobalSamplers.hlsl`）已声明 `sampler_LinearClamp`，Compute 中重复声明导致 DX12 编译报错；移除重复声明并增加 `causticRt` 实测 GPU 回读断言（`cMax >= 1.25`）后确认 0 错误/0 警告真运行。
3. **离线法线梯度符号核验**：`_shift2d(arr, 0, +step)` 右移图像等价采样 `x - step`，初版导致前向 Splat 法线梯度反号；修正后 5 档消融呈严格单调下降。

## 验证证据（Unity 6000.7.1f1 / Direct3D12 / NVIDIA GeForce RTX 5070）

- **5 档逐项离线消融**（T4 同口径留出 49,152 px + `R16F` 盲区压力集平凸透镜与薄板 32,768 px）：
  - `T4 旧基线 (R16F 局部 5-Tap MLP)`：T4-Val 阴影区 `70.5%`（全域 `18.3%`）| 压力集阴影区 `60.9%`
  - `+缺口 1 (RG16F 厚度+背面深度)`：T4-Val 阴影区 `50.7%`（全域 `15.2%`）| 压力集 `58.3%`
  - `+缺口 1+2 原始前向 Splat`：T4-Val 阴影区 `39.1%`（全域 `14.2%`）| 压力集 `53.7%`
  - `+缺口 1+2 固定盒式滤波 Splat`：T4-Val 阴影区 `34.6%`（全域 `12.7%`）| 压力集 `42.3%`
  - **`T4.5 完整混合 (RG16F + Splat + 神经焦散滤波)`**：T4-Val 阴影区 **`19.1%`**（全域 **`10.8%`**，区外 `10.3%` 逼近 10.2% MC 噪声底）| 压力集 **`34.6%`**
- **缺口 3 离屏阴影视锥剔除（Unity 实测）**：`offscreen_in_main_cam = false`、`offscreen_in_shadow_frustum = true`、`distractor_culled = true`（**ALL PASS**），旧主相机剔除保留 `0` 投射体，新阴影剔除保留 `1` 离屏水晶并恢复地面投影与焦散（最大像素差 **`1.946`**）。
- **平凸透镜 `R16F` 盲区实测**：最大像素差 **`8.283`**；全部 4 组捕获缓冲 **0 NaN**。
- **2048² 同步墙钟耗时**（72 样本/组，ARGBHalf）：
  - `T4 旧版接收器`：中位 **0.806 ms**（P95 0.961 ms）
  - `T4.5 Compute Splat (256²→128²)`：中位 **0.092 ms**（P95 0.195 ms）
  - `T4.5 混合接收器 (2048²)`：中位 **0.904 ms**（P95 1.084 ms）
  - `T4.5 端到端全链路`：中位 **0.944 ms**（P95 1.135 ms，相对旧版 **+0.138 ms**）

## 产物索引

- 交互对比页：[T45/compare.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T45/compare.html) · 总览页：[index.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · 模块说明：[README.md](../../../Assets/Mine/Neural/Neural%20Transparent/README.md)
