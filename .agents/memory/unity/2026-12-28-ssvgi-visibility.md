# SSVGI Scene 视图接收物体消失

- 用户现场为未保存的 Static 模式，磁盘为 Hybrid。未保存或重载用户场景。对象均开启、图层可见，Renderer.isVisible 甚至为真，10 个 MeshRenderer.localBounds 的 extents 却全为零，源 Mesh.bounds 正常。ResetLocalBounds 和 ResetBounds 对 Wave 无效。将 MeshFilter.sharedMesh 置空后立即接回同一个 Mesh，Wave 恢复，再处理其余 9 个，10 个包围盒均匹配。见 [最初](../../../tmp/sessions/2026-12-28-ssvgi-visibility/output/before.png)、[单个恢复](../../../tmp/sessions/2026-12-28-ssvgi-visibility/output/rebindwave.png)、[重新编译后](../../../tmp/sessions/2026-12-28-ssvgi-visibility/output/final.png)。
- 预览场景重开、Static 标记开关、重新收集、CopyMesh 普通重写都未复现。临时 Mesh 副本以 DontNotifyMeshUsers 重算包围盒可构造相同失配，MarkModified 即可恢复。原始触发事件不明，不能归因于静态 GI。
- [本轮改动](../../../tmp/sessions/2026-12-28-ssvgi-visibility/output/visibility.patch) 在更新接收表面与烘焙后刷新管理器时，只对源网格有效但渲染器局部包围盒完全为空的非合批接收者先 MarkModified，再按需重绑。CheckStaticSetup 覆盖失配、重复刷新和自定义包围盒。CheckStaticGI 和 CheckBakePipeline 同样通过。
