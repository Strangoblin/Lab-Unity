# ToonOutline 程序化纹理与短核 LIC

- `SampleSpeedLinePattern` 用等比坐标生成横向交错短线，返回覆盖率。`SampleSpeedLine` 按局部运动矢量与帧时间换算的速度反向偏移采样坐标，以相差半周期的两层淡化回绕。每层在稳速下沿运动方向前进。交叉淡化时两层可短暂叠加。
- LIC 保留双向逐点更新方向，中心权重 4，两侧各两点，权重 1 和 0.5。步距为屏高的 1/360，最大采样跨度为屏高的 1/90。速度为零时剔除，已有零阈值设定可继续使用。轮廓输出为黑线白底灰度预览。
- Metal Shader 五 Pass 零消息。640×360、1280×720 胶囊测试中，同姿势的运动帧与补帧保持相同覆盖，线纹继续移动。实际停止后第二零速帧清空。旋转实拍可见局部偏移，线纹维持底纹的横向构造。
- 验证产物在 `tmp/sessions/2026-11-26-toon-outline-speed-line/output/`。

## 线条裁剪与着色

轮廓输出改为按 LIC 覆盖率裁剪。覆盖率低于 0.5 时丢弃，保留片元输出 `_LineColor.rgb` 和 Alpha 1。Metal 五 Pass 零消息，640×360 和 1280×720 的临时洋红材质验证显示主体和背景从线间露出，零速第二帧清空。截图与统计在 `tmp/sessions/2026-11-26-toon-outline-line-color/output/`。

## 恢复 Hash 噪点

先以固定屏幕空间 Hash 噪点验证弧线。LIC 恢复中心加正反各 6 步的等权采样，步距为屏高的 1/240，实际步数随离屏或零速提前终止。以 0.55 裁剪均值并保留 Line Color。Metal 五 Pass 零消息。平移实拍呈水平纹，旋转呈弧纹，旋转图中相隔 4 像素的遮罩变化率沿切向为 26.6%，沿径向为 39.3%。640×360 和 1280×720 同姿势的运动帧和补帧截图一致，第二个零速帧清空。证据位于 `tmp/sessions/2026-11-26-toon-outline-hash-lic/output/`。

Hash 网格密度与取值收进 `SampleSpeedLine(uv, aspect)`，中心和两侧步进共用取样入口。LIC 步距与底纹密度各自定义。Metal 五 Pass 零消息，静止、横移、旋转共 7 张图与抽取前逐字节一致。对照结果在 `tmp/sessions/2026-11-26-toon-outline-sample-speed-line/output/comparison.txt`。

## 速度驱动底纹滚动

`SampleSpeedLine(uv, aspect, velocity)` 以等比屏高每秒为速度单位，Hash 底纹沿局部运动方向以 0.5 倍速滚动。两个 0.25 秒相位交错，淡化集中在交接附近。Metal 五 Pass 零消息，胶囊 4/8 px 每帧匀速平移时，同相位的遮罩最佳匹配位移为 1/2 px 每帧。旋转保持弧纹，640×360 与 1280×720 均验证补帧可见、连续零速第二帧清空。证据位于 `tmp/sessions/2026-11-26-toon-outline-speed-scroll/output/`。

## 透明线条

`Outline` Pass 使用直通 Alpha 混合，去掉 LIC 覆盖率硬裁切。RGB 取 Line Color，Alpha 为 `coverage * saturate(speed)`，其中 speed 是每帧位移占屏高的比例。Metal 五 Pass 零消息，640×360 和 1280×720 的同姿势回读确认运动帧和首个零速帧均朝线色混合，第二个零速帧与后续静止帧 RGB 一致。对照图位于 `tmp/sessions/2026-11-26-toon-outline-transparent/output/`。
