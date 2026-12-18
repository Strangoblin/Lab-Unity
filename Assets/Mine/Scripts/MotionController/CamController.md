# CameraRigController — 相机控制系统

> 记录日期: 2026-06-15
> 参考: [ShaderStructure.md](../../../MarkDowns/ShaderStructure.md) 代码注释风格

---

## ToonMotion 顶点形变

手操测试可打开 [`ToonMotionTest.unity`](ToonMotionTest.unity)。进入 Play Mode 后，WASD 或方向键移动胶囊，空格跳跃，鼠标绕看，滚轮缩放，Esc 释放光标。可以在平台上跳跃，也可以从任一侧走下 1.1 m 的平台观察落地回弹。

`RigidbodyMover` 的「跳跃」组可调整目标高度、上升重力倍率和下降重力倍率。默认目标高度为 1.25 m，上升用 0.65 倍重力，下降用 2.4 倍重力。空格每按一次只尝试一次起跳，刚体需要处于地面支撑上。

在物体上添加 `MotionController`，并给它的 Renderer 使用 [`Render/Toon`](../../Shaders/Render/Toon/Toon.shader) 材质。该 Shader 同时提供顶点形变、Toon 光照与运动 LIC 描边；形变在 `ToonMotion.hlsl`，描边在 `ToonOutline.hlsl`。组件默认查找同节点的 Renderer 和最近的父级 Rigidbody。Renderer 在子节点时，可以在 Inspector 指定它。用 Rigidbody 碰撞触发回弹时，把组件挂在接收碰撞回调的 Rigidbody 节点上。

`Assets/Mine/Shaders/Render/Toon/ToonDemo.unity` 沿用 `ToonMotionTest` 的手动控制（WASD/方向键移动、空格跳跃、鼠标绕看与滚轮缩放）和跟随相机，仅把相机 Renderer 索引设为 2（`ToonOutlineDemoRenderer`，MotionFeature 与 ToonOutlineDrawFeature 均启用）并补齐描边材质参数。运动速度线使用 `MotionFeature` 自绘的 `ToonWorldMotion` Pass：在当前相机下投影形变前后世界位置生成屏幕 UV 位移，不再依赖 URP 相机运动矢量，因此跟随相机不会抵消速度线。进入 Play Mode 后手动移动或跳跃胶囊即可同时观察形变、Toon 光照与运动描边。

进入 Play Mode 后，让物体起步、反向或从地面上方落下。沿输入方向加速时身体后倾。挂有 `RigidbodyMover` 时使用它的移动意图，其他物体使用实际运动方向。`Shape Blend Time` 调节水平回正与接续速度。

「阻力项」内的 `Drag Bend` 默认 0.10，达到 `Reference Speed` 时保持该幅度的后倾，较低速度按水平速度的平方减弱。它叠加到起步侧弯上，随着松键减速平滑回正。设为 0 可关闭持续后倾。

「碰撞弹性」的弹簧参数为自然频率和阻尼比，默认 2 Hz 和 0.38。碰撞时，把合冲量换成局部坐标下的速度变化。有支撑接触时，纵向分量驱动压缩。横向分量给 XY 和 YZ 截面共同确定弯曲方向和幅度。蹬地与落地沿用当前形状，弹簧在物理步用解析解推进，渲染时插值相邻两步的应变。可调用 `PlayImpact(1f)` 手动注入一次纵向冲击。

`Fall Stretch` 默认 0.22。下落速度接近 `Reference Speed` 时，纵轴在弹簧倍率 `s` 上增加最多 22% 的相对拉伸，横轴仍按弹簧倍率各乘 `1 / sqrt(s)`。弹簧本身保持体积，下落拉伸单独增加体积。触地后额外拉伸按 `Shape Blend Time` 平顺收回，碰撞和刚体质量由原 Collider 和 Rigidbody 决定。

底部锚点取 Renderer 局部包围盒底面中心。XY 和 YZ 截面共用归一化高度 `t`，分别把各自的剪切量乘以 `t²(3−t)/2`。底端侧移与斜率为零，顶端达到设定振幅。各 Pass 共用形变，局部法线随高度更新。以后若改成非线性的高度曲线 `y' = g(y)`，等体积部分可用 `r(y) = 1 / sqrt(g'(y))` 补偿，前提是 `g'(y) > 0`。

测试胶囊将软度权重烘焙到 UV4（`Mesh.SetUVs(3, ...)`）。`x` 为 0～1 的软度，`yzw` 为权重在对象空间的位置梯度。测试网格用 `0.25 + 0.75 * t²(3−2t)`，从底部的 0.25 平滑过渡到顶部的 1。打开材质的 `Vertex Softness (UV4)` 后，Shader 用权重乘顶点位移，并用梯度修正法线。普通网格使用开关默认值，统一采用全量形变。

用 [`ToonMotionSoftnessCompare.unity`](ToonMotionSoftnessCompare.unity) 观察开关差异。场景在 Edit Mode 固定同一组压缩和侧弯，左边为均匀形变，右边开启 UV4 软度。选中 `Right - Baked Softness`，在 Mesh Renderer 的材质中切换 `Vertex Softness (UV4)`，重点观察高度参考线附近的轮廓。

测试胶囊的圆柱中段有八个高度分段，新增的七圈顶点使用同一软度函数重新计算 UV4 权重与梯度。顶点细分让沿高度变化的弯曲曲线和 Toon 明暗分界在渲染时有足够的采样点。

## 概述

基于双层级空物体旋转的 FPS 风格相机控制器。将旋转拆分为 Yaw（水平）和 Pitch（垂直）两个独立层级，配合 WASD 局部空间移动，提供无漂移、可扩展的相机操控。

## 层级结构

```
CameraRig (root, 挂载 CameraRigController)
└── YawPivot (空物体)
    └── PitchPivot (空物体)
        └── Main Camera
```

| 层级 | 职责 | 旋转轴 | 旋转空间 |
|------|------|--------|----------|
| YawPivot | 水平旋转 | 世界 Y 轴 | `rotation`（全局） |
| PitchPivot | 垂直旋转 | 局部 X 轴 | `localRotation`（相对父节点） |

## 参数

| 参数 | 类型 | 默认值 | 说明 |
|------|------|--------|------|
| `_yawPivot` | Transform | 自动解析 | 第一层水平旋转节点 |
| `_pitchPivot` | Transform | 自动解析 | 第二层垂直旋转节点 |
| `_mouseSensitivity` | float | 2 | 鼠标灵敏度倍率 |
| `_pitchMin` | float | -89 | 俯角下限（度） |
| `_pitchMax` | float | 89 | 仰角上限（度） |
| `_moveSpeed` | float | 5 | WASD 移动速度（单位/秒） |
| `_lockCursorOnClick` | bool | true | 点击鼠标左键锁定光标 |

## 输入映射

| 输入 | 行为 |
|------|------|
| 鼠标 X | YawPivot 绕世界 Y 轴旋转 |
| 鼠标 Y | PitchPivot 绕局部 X 轴旋转（Clamp ±89°） |
| W / ↑ | 向相机前方移动 |
| S / ↓ | 向相机后方移动 |
| A / ← | 向相机左方移动 |
| D / → | 向相机右方移动 |
| Esc | 释放光标 |
| 鼠标左键 | 锁定光标（当 `_lockCursorOnClick = true`） |

## 关键实现细节

### 1. 双层级旋转的目的

将 Yaw 和 Pitch 分离到两层空物体，避免直接操作相机的欧拉角导致的万向节锁和累积误差：

- **YawPivot** 始终绕世界 Y 轴旋转，`rotation` 直接设置为 `Quaternion.Euler(0, yaw, 0)`
- **PitchPivot** 绕父节点的局部 X 轴旋转，`localRotation` 仅包含 Pitch 分量

两层互不干扰，修改任意一层不影响另一层的参考系。

### 2. 移动的水平面投影

WASD 移动方向取自相机的 `forward` 和 `right`，但将 Y 分量清零后归一化。这样无论相机俯仰角度多大，移动始终在水平面上进行，速度保持恒定：

```csharp
forward.y = 0f; forward.Normalize();
right.y   = 0f; right.Normalize();
```

### 3. 自动层级解析

若 Inspector 中未手动赋值 `_yawPivot` / `_pitchPivot`，`Awake` 阶段会按 `Child(0)` → `Grandchild(0)` 的顺序自动查找，降低手动装配出错的概率。

### 4. 光标管理

- Play Mode 启动时自动锁定光标
- Esc 释放光标方便操作 Editor
- 鼠标左键重新锁定（可配置关闭）

## 使用方式

1. 在场景中创建如下层级：
   ```
   CameraRig (空 GameObject, 添加 CameraRigController)
   └── YawPivot (空 GameObject)
       └── PitchPivot (空 GameObject)
           └── Main Camera
   ```
2. 将原 Main Camera 拖入 PitchPivot 下
3. 进入 Play Mode，移动鼠标旋转视角，WASD 移动

## 扩展方向

| 方向 | 说明 |
|------|------|
| 加速/奔跑 | Shift 加速、Ctrl 减速，乘以速度倍数 |
| 惯性/平滑 | 旋转和移动加入 `SmoothDamp` 插值 |
| 碰撞检测 | 移动前做 `SphereCast` 防止穿墙 |
| Q/E 升降 | 沿世界 Y 轴上下移动 |
| 手柄支持 | 接入 Input System 的 Gamepad 摇杆 |
| 移动端适配 | 触摸滑动旋转 + 虚拟摇杆移动 |
