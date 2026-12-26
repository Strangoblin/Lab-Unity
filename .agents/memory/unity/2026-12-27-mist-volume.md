# Mist 接入 SSC 体积库（2026-12-27）

- 公共改动见 68ff9ef（Volume_TakeStep、VolumeScroll）与 d0b5786（纹理采样权重和与 GPU 验证）。SSCFeature 与 Mist 共用双精度相位。保留 SSC 原始权重与输出覆盖率，Mist 除以实际权重和，输出透射率。
- [Mist 参数与路径](../../../Assets/Mine/Scripts/FieldManager/Mist/README.md)。保留 MistFieldProvider 单一入口，FieldManager.prefab 的雾绑定 Voronoi.asset。删除旧的程序噪声和独立 HG 计算。旧速度、方向、顶底色与光探针距离迁移到新字段。程序噪声与纹理无等价映射。纹理使用 sRGB 解码后的 R，阈值 0.08，二次散射 1，Scale 6.4。两种路径均以吸附中心建立局部空间，Mesh 观察点和探针分别查地面。未加入流体解算。
- 用户原有未提交或未跟踪部分保留在工作区。取证目录 `tmp/sessions/2026-12-26-mist-volume/`。其中 `mist-alignment.patch` 仅含本阶段十个文件相对 before 的差异，反向检查通过。中断恢复时 Editor 已关闭，确认工程无进程、场景文件已有 1 米覆盖后启动原工程；未写入或回退 MistDemo.unity，未把场景差异放入补丁。预制体厚度仍为 4.2 米。

## 已验证

- Unity 6000.7.1f1，RTX 5070，Direct3D 12，编辑模式。Mist 四个 Pass 的 AABB 和 Mesh 编译通过。`visual-20261226-161014` 内有 24 张图及 metadata.txt。三档质量、1/3/7/13/37 步、厚度、纹理采样次数、边缘、二次散射、无纹理一致性和缺少 Compute 回退 AABB 均通过。主视角、掠射、雾内三对 Mesh 高度独立性 PNG 逐字节相同。测试前后场景未标脏。
- VolumeChecks 21 组通过。SSCCompileCheck 两个 Pass 零消息；TierCheck `tmp/sessions/ssc-volume-tiers-209e4386` 通过。与公共化前的双层 Shader 比较见 `tmp/sessions/2026-12-26-ssc-density-ab-430ef301`，仰视合成 RMS 低于 4e-6。
- 1920×1080 Medium、厚度 1 米、每模式每机位 36 次、整条渲染请求含单像素同步回读的墙钟中位数（毫秒）。`benchmark-20261226-160601` 主视角 / 掠射 / 雾内 AABB 为 3.588 / 4.070 / 4.468，Mesh 为 3.540 / 4.189 / 4.368。`benchmark-20261226-160701` 为独立 Mesh 对照，固定 12 步为 3.489 / 3.948 / 4.317，自适应为 3.421 / 4.249 / 4.459。其他效果仍运行，不能据此推断单 Pass GPU 成本。

## 未验证与限制

未跑 Play 连续跟踪、Metal、XR 和动态分辨率。2.5D 单层高度仍无法表达桥面上下两层，薄层掠射时可见少量颗粒。颜色与噪声分布已改变。
