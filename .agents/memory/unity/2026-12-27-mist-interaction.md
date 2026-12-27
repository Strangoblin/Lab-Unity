# Mist 阶段 B · 运动拖拽与体积排挤

`cd44bde` 见 [Mist 物体互动](../../../Assets/Mine/Scripts/FieldManager/Mist/README.md#物体互动)。Local Fog → Planar Flow → Interaction 为 0–5，默认 0。无管理器的 MistDemo 直接取 Anchor 的 MeshRenderer。原位置 (-10.99,4.1,0) 正下方地表约 1.41，球体高于基础雾层，建议以 (-18,4.1,-2) 附近作为接触测试点。有管理器时通过键 mist 注册 MistInteractionProcessor，在 Interactors 显式指定闭合网格，按管理器的 SnappedCenter 与 AreaSize 裁切。无处理器时停用。

运动捕获由 Mist 在 MotionController 之后的固定步请求。显式记录两次模拟姿态，复用 ToonMotion_SurfaceOS，按相同网格投影并裁切前后姿态，正反面有符号高度积分得到雾内占比。保留 Interaction 原有表面的穿透图。RG 为世界 XZ 速度，B 为覆盖率，A 为每秒覆盖率变化，进入散度右端与阶段 A 外部源相加。静态高度捕获时临时排除活动互动对象。尚未支持蒙皮、动态硬障碍与雾量守恒输运。

Unity 6 D3D12 Edit Mode，InteractionCheck 验证了 Anchor、双物体、悬空/浸没、平移/旋转/Toon 弯曲、域偏移、补步、外部散度叠加、障碍排除和两层开关。3.75 m/s 输入实测 3.7461，半浸没方块前后变化率 ±3.748 s⁻¹。对照回放在 `tmp/sessions/2026-12-27-mist-interaction/output/compare.html`。回归记录在 `tmp/sessions/2026-12-27-mist-interaction-da7e5c0d/output/result.txt`、`tmp/sessions/2026-12-27-mist-source-92482c97/output/result.txt`、`tmp/sessions/2026-12-27-mist-flow-6ca1d706/output/result.txt`、`tmp/sessions/2026-12-27-mist-panel/visual-20261227-135037/metadata.txt`。强制编译 Toon 7 个 Pass 和捕获 3 个 Pass 无消息，Mist 5 个 Pass 仍报 Mist_TransportDensity / Mist_IntegrateRay 三条可能未初始化警告。未测 Play 与 Metal，原场景、预制体和两个设置文件哈希未变。
