# TerrainManager 沙漠与雪山

- 取舍与复现见 [TerrainManager README](../../../Assets/Mine/Scripts/TerrainManager/README.md)。基准 8e0bd987，生成路径 55bea742，实验场景和自检 d0f54142。原单块 CPU 提供者、快照、三角剖分、草查询保留。
- 在 Apple M2、Unity 6000.7.1f1、Metal 验证。C# 编译及 ShaderUtil 检查通过。旧 TerrainCoreChecks 通过。LandformLab 编辑与 Play 均跑 LandformChecks，沙漠 86,625、雪山 51,681 个 GPU 顶点位置和 UV 与 CPU 网格对应，公共边 385 点高度一致。沙浪间距变为 1.7 倍及雪线改至 0.78，R8 差超过 4 的像素分别为 307603/345281、102745/205761，几何未变，恢复后图逐字节相同。
- 首次编译遇到 HLSL 保留字 line，已改名。Editor 重载后 didStart 可能为 false，GPU 在 OnEnable 恢复。Editor 失焦且暂停跑帧时，Play 中旧表面等待帧末 Destroy，临时启用后台运行核对下一帧各剩一个，截图后已还原。重新打开场景两块均自动生成。
- 预览使用网格光照和单通道地貌，非最终材质。实际相机输出在本次 tmp/sessions/2026-12-30-terrain/output/ 下，combined、geometry、landform 三图可由实验场景复现。边缘局部仍可见三角形锯齿。生成时 GetData 同步回读顶点样本，未做流式加载或 GPU 耗时基准，未验证其他 GPU。
