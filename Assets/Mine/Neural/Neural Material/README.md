# Neural Material · 薄层材质

[L1 三层介质对比页](Offline~/results/L1/compare.html) · [训练数据](Offline~/results/L1/fit.json) · [Unity 验证](Offline~/results/L1/gpu.json) · [计时明细](Offline~/results/L1/timing.csv)

## L1 使用与结论

在浏览器打开 L1 对比页，切换 Unity 球体、三种光向的离线叶片和三组 GPU 参数扫描。勾选绝对误差后，左列保留参考，其他两列显示在线性空间放大 20 倍的误差。Unity 中可直接使用 `Runtime/ThinLayerL1.mat`，Output 提供 Reference、Neural 和 LUT 三个独立的片元变体。材质预设为 Neural，已绑定查找表。输入范围及 UV 扫描与 L0 一致。

| L1 验证 | MLP | 非均匀 LUT |
|---|---:|---:|
| 原测试集 65,536 点 | 1.61% | 1.32% |
| 独立复测 131,072 点 | 1.61% | 1.32% |
| 厚度留段 | 1.95% | 1.45% |
| 掠射光 | 6.10% | 1.32% |
| GPU 扫描 98,304 点 | 1.96% | 1.12% |
| URP 球体 | 1.86% | 1.31% |

以上均为相对解析参考的 NRMSE。保留厚度段只从网络训练集排除，LUT 直接按公式采样。掠射区域网络绝对 RMSE 为 0.0010。D3D12 的网络推理与 CPU 对照最大绝对差 1.79e-7，硬件双线性查表与 CPU 插值最大差 0.00071。离线双线性插值与硬件采样采用不同容差。三个实现均使用相同的光学输入。

### 参考模型和边界

`Offline~/l1.py` 与 `Runtime/LayeredTransport.hlsl` 实现对称的表皮、叶肉、表皮三层介质，厚度比例为 12%、76%、12%。层内采用 Kubelka–Munk 双通量解，逐通道计算反射率 R 和透射率 T。对上层 a 与下层 b，反复散射项为 g = 1 / (1 − Ra Rb)，合成反射率为 Ra + Ta² Rb g，透射率为 Ta Tb g。上层须对称。关闭两次合成中的反馈项后，全域误差为 4.38%。项目 Fabric 的双通量实现提供了参考，但其背景合成没有独立下层透射率，本实验按目录隔离约定使用专用计算。

PyTorch 端验证零厚度极限、非负性、选取样本的 R + T ≤ 1 以及自动微分梯度。用一阶薄片连续倍增 22 次交叉检查层内闭式解，最大绝对差 9.6e-8。参考 [分层材质的 adding/doubling 思路](https://www.cs.cornell.edu/projects/layered-sg14/layered.pdf)。这里采用双通量近似，入射和观察角对光程的修正、出射方向增益均为经验项。没有求解完整角分布、粗糙界面、非局部散射，参数也未经真实叶片标定。

网络固定为 L0 的 5 → 16 → 16 → 3。解析式的层内和层间计算可化为有效厚度 d ∈ [0,3] 与色素浓度 p 两维。LUT 按 d = 3u² 分配采样点，运行时取 u = √(d/3)，方向增益与余弦在表外计算。反射和透射各占 8 × 6 个 RGBAHalf 像素，共 768 B。等尺寸均匀表误差为 3.92%。网络的 838 B 和 LUT 的 768 B 都仅指原始数值载荷，不代表编译大小或 GPU 实际分配。

### 复跑

1. 沿用下方 Python 环境。在本目录执行 `python -B Offline~/l1.py` 可重训并更新权重、查表源数据及拟合报告。只验证已有资产可跳过重训和烘焙。
2. 重训后执行 **Tools → Neural Material → Bake L1 transport LUT** 更新本目录的 LayerFlux.asset。执行 **Tools → Neural Material → Check L1** 验证材质副本。批处理可用 `Lab.Neural.LayeredCheck.BakeAndCheck` 一次烘焙并复验 L0 与 L1。
3. 执行 `python -B Offline~/compare_l1.py` 核对导出数据、重建 HTML、JSON 和 CSV。与 L0 共用网格输入、样本生成、训练器、权重导出和显示样式，L0 原有输出已复跑确认不变。

### 计时条件

Unity 6000.7.1f1、RTX 5070、D3D12、PC_RPAsset 的 UniversalRenderer，renderScale 为 1。临时预览场景使用原点单位直径球、正交相机 (0,0,−2)、orthographicSize 0.665、方向光欧拉角 (25,70,0)，关闭阴影与后处理。1920 × 1080，球体理论覆盖约 25%。只切换片元变体；相机沿用项目 Renderer，时间未冻结，材质不读取时间。先为三个变体各预热 20 次，再按六种排列轮换，每块预热 8 次、记录 12 次。相机和材质副本由预览任务释放，恢复原活动 RT。

计时覆盖 SubmitRenderRequest 至 ReadPixels(1×1) 完成。解析、网络、查表的全样本中位数为 1.597、1.645、1.648 ms。各轮相对差方向不一，无法分辨可靠速度差异。未测纯 GPU 时间或 Metal。

## L0 基线

[打开离线对比页](Offline~/results/compare.html) · [拟合数据](Offline~/results/fit.json) · [Unity 读回核对](Offline~/results/gpu.json)

本目录独立于 Mine 中的其他材质和共享库。Unity 只需工程自带的 URP，训练和对照脚本放在 Unity 忽略的 `Offline~/` 中。没有额外的运行时组件、神经网络包、场景或 Renderer Feature。

## 先看结果

- 用浏览器打开对比页，在 Unity 球体、三种离线叶片光向和三组 GPU 参数扫描之间切换。每组从左到右为解析、网络、线性逐通道绝对差 ×20。图像转 sRGB 后显示，过亮处仅显示截断，不影响统计。
- `Runtime/ThinLayerL0.mat` 可直接赋给有法线的网格。建议用白色方向光，关闭后处理。Output 可切换 Reference、Neural、AbsoluteError 和 Split。Split 使用网格 UV.x 分界，不保证在画面中心。Error Gain 只影响误差视图。
- 勾选 UV Parameter Sweep 可在 UV 0–1 的平板上观察参数面。横轴由背光到正光，纵轴由薄到厚。该模式不读取场景光和网格法线。关闭后使用实际法线、观察方向和 URP 主光，当前未计算阴影、环境光、高光或附加灯。
- 球体代表弯曲的双面薄片，光学厚度恒定。叶片以程序函数合成叶脉和表面起伏，未加载项目树木资产。

## L0 数据契约

`Runtime/NeuralThinLayer.hlsl` 中的 `NeuralMaterial_Evaluate(NeuralMaterialInput s)` 与 `L0Reference(s)` 共用输入，返回单位白光下、已含投影余弦的线性 RGB 响应。调用方乘光色和衰减一次，不再乘 N·L 或重复着色。这里没有进行跨像素传播。

| 输入 | 有效范围与意义 |
|---|---|
| NdotL | [-1, 1]，法线朝向观察者，负值表示透射 |
| NdotV | [0, 1]，V 指向观察者 |
| LdotV | [-1, 1]，L 指向光源，三项来自同一组合法方向 |
| opticalDepth | [0, 2]，无量纲光学厚度 |
| pigment | [0, 1]，预设介质的色素浓度，与艺术底色解耦 |

解析基线用随厚度饱和的 Lambert 响应表示正面散射，用分通道 Beer–Lambert 吸收和简化方向因子表示背光透射。系数为合成测试值。PyTorch 的 `reference` 可对物性参数求导，训练只用监督值。L0 不验证真实叶片光学、多次散射、互易性或完整能量守恒。

训练用半球分离编码 0.5 × (μ + sign(μ))，μ 为 N·L。其他输入线性映射至 [-1, 1]。网络两层 ReLU，末层截断至 [0, 1] 后乘 |μ|，保证明暗交界为零。厚度趋零时正面响应可能仍有微小残差。导出脚本生成 `Runtime/L0Weights.hlsl`，以四通道分组展开。419 个参数取 FP16 可表示值，HLSL 使用 float 常量和 FP32 运算。838 B 是紧密打包半精度参数的理论大小，未测编译后存储、带宽或耗时。

## 从头复跑

1. 在本目录用独立 Python 3.12 环境安装 `Offline~/requirements.txt`，本次使用 PyTorch CPU wheel。执行 `python -B Offline~/l0.py` 重训 8、16、32 宽三个网络，覆盖拟合报告和 16 宽权重。只核对当前版本可跳过训练。
2. 等 Unity 导入完成后，执行 **Tools → Neural Material → Check L0**。批处理也可用项目对应版本的 Editor 加 `-batchmode -quit -projectPath "<项目根目录>" -executeMethod Lab.Neural.NeuralMaterialCheck.Run`，需要图形设备。避免同时打开同一工程两次。
3. 执行 `python -B Offline~/compare.py`，重新解析 HLSL 常量、核验模型摘要与测试集误差、逐像素比较 Unity 读回、生成自包含 HTML 和 JSON。两步之间若改过 Shader 应重新读回。中间二进制保存在 `Offline~/results/gpu/`，不纳入版本库。对比页保留为本阶段可直接查看的基线。

验证入口使用材质副本、全浮点 RT 和临时预览场景，不保存场景。参数扫描走 Forward Pass 的 UV 分支，每组 256 × 128。球体走实际 URP 相机与主光路径，256 × 256。两组读回均为线性 RGB，球体结果包含相机管线的中间格式影响。

## 验收与后续

训练固定种子 2030，Sobol 生成 262,144 个候选点，排除厚度 [0.85, 1.05] 后保留 235,931 个。独立扰动的 65,536 点覆盖完整域，其中 6,554 点位于保留厚度段。AdamW 训练 48 轮，损失为线性 MSE 加 0.12 倍 asinh(6x) 空间 MSE。测试集不参与训练。NRMSE 为误差 RMS 除以参考 RMS，P95、P99 取所有通道绝对误差的分位数。

16 宽模型的全域、保留段、GPU 扫描及球体 NRMSE 分别为 1.39%、2.25%、2.00%、2.25%，均低于 3%。GPU 扫描中解析和网络各自对离线实现的最大绝对差均低于 1e-5。掠射光 |N·L| < 0.1 单独报告，NRMSE 3.06%，绝对 RMSE 0.00063。仅验证 Windows D3D12 默认 Forward 变体。

项目现有 SSS LUT 基于曲率扩散，Fabric 使用方向光学厚度和双通量模型。本实验只沿用响应包含余弦的约定，独立实现 L0 的简化公式。下一步 L1 可替换为分层介质多次散射参考，在相同输入下与解析、分解 LUT 比较精度和 GPU 增量耗时。L0 通过仅表示流程可用。
