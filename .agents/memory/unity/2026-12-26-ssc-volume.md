# 2026-12-26 SSC 先行抽取体积公共库

## 边界与代码

- Mist 当前计算核负责清理、重投影和衰减。未实现流体交互。本阶段未修改 Mist、场景、Renderer 或 SSGI。
- `Assets/Mine/Special/HLSL/VolumeProcessor.hlsl` 为统一入口。空间 f9f7587、纹理与边缘 8f4f1d8、光照与积分 82e1e5c、步进与 GPU 校验 82c4eb9、[输入输出约定](../../../Assets/Mine/Special/HLSL/Validation~/VolumeProcessor.md) d4a5353。
- 复用 RayStep 的几何计算，按带符号区间分配步长，区间内按四段 LOD 累计上界覆盖全部预算。内部使用预乘散射与透射率，SSC 输出 alpha 为 1 − T。双层按入口排序，各有独立的 XZ 锚点、边缘渐隐、纹理和光照。并集同步发布给 SSGI。
- 保留质量档映射和旧预算。stepCount 正值覆盖每层步数，0 跟随原预算。textureTaps 限制每次密度查询的采样数（1–5，默认 5）。
- SSC 接入依赖原有未提交双层云代码，未将这些文件加入公共库提交。本次六个文件相对接手时的差异存于 `tmp/sessions/2026-12-26-ssc-volume/ssc-integration.patch`，已通过反向应用检查。源快照在同目录 SSC 下。[当前验证命令](../../../Assets/Mine/Shaders/PostProcess/SSC/Validation~/README.md)。

## 验证

Unity 6000.7.1f1、RTX 5070、D3D12、MistDemo 编辑模式。两个 Pass 编译零消息。VolumeChecks 的 20 组 GPU 结果通过，包括 14 个步数的均匀介质解析值。TierCheck 见 `tmp/sessions/ssc-volume-tiers-01f9c724/report.json`。三档、6 个自定义步数、非方形并集和同步平移通过，设置已恢复，场景前后均未标脏。只平移两层的 RMS 为 0.35371，相机与两层同步平移的 RMS 为 0.00024024。

A/B 固定 64 步、5 tap、速度零、纯色背景、960×540 ARGBHalf。旧版使用临时 Hidden Shader 和 64 步宏。最初旧版 Int 与新 Integer 类型冲突产生 20:23:56 的日志，统一测试属性类型后重跑未新增错误。原始报告见 `tmp/sessions/2026-12-26-ssc-volume/ab-{below,above,inside,single}.txt`。

| 视角 | 原分辨率合成 RMS | 1/4 分辨率合成 RMS |
| --- | ---: | ---: |
| 仰视 | 2.869e-6 | 4.012e-6 |
| 俯视 | 1.551e-6 | 6.381e-7 |
| 云内 | 2.132e-5 | 1.080e-5 |
| 单层 | 1.987e-6 | 3.983e-6 |

自对照零差。新旧合成最大通道差值 0.01654。ShowSSC 相机读回最大差值 0.3135，RMS 最大 2.791e-4，未直接读取原始云 RT。可能与局部坐标运算舍入和密度硬阈值有关，尚未定位到单一原因。未验证 Metal、GPU 性能、动态滚动的跨版本误差或全部历史脚本。

## 后续

Mist 接入时保留 MistFieldProvider 唯一配置入口。Mesh 应从雾场 UV 与相对地表高度计算采样坐标，光探针也需查询对应位置的地表。公共的 Volume_GroundUVW 已有测试，盒体 Volume_March 尚未接地表查询。流体交互放在渲染整理之后。
