# 小屋 Scene 视图观察

- 在 Unity 6000.7.1f1 / Metal 打开 `Assets/Mine/Scripts/SSVGIManager/Demo/EmberfallCottage.unity`，Quality 选 SSVGI_Pipeline。SSVGIManager 选 Static VGI，Discover Static 与 Show Static Probes 开启，Display 为 Vertex GI，输入为 Diffuse GI，Sampling Camera 留空。原场景每四次重绘观测一次，Scene 视图停止重绘时可能保留缩放前的稀疏点。改为 Every Frame 便于观察。本次只在内存中切换，未保存场景。
- 以场景主相机方向、Scene 视图 1295 × 758、间距 8 px，从正交尺寸 6.2 缩到 24.8 再回到 6.2，按 SceneView.camera 读回驻留点 4766 → 336 → 4766。原实拍 HTML 需要同目录 PNG。单文件预览将图片内嵌为 data URI，避免预览器不提供相邻资源。
- macOS 多屏 Retina，Scene 窗口位于负 X 坐标，unityctl 窗口截图只取到局部。尝试将窗口位置和乘以 pixelsPerPoint 的宽高直接交给 InternalEditorUtility.ReadScreenPixel 时，触发 displayID 与 image 断言并导致 Unity SIGABRT，堆栈含 ReadScreenPixelsImpl 和 NSBitmapImageRep。已重开恢复，避免重复调用此接口。改用相机探针读回核验。
