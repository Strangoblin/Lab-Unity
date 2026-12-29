# CurveGenerator 兼容层

场景编辑、实例和数据保存入口已迁至 [CurveManager](../CurveManager/CurveManager.md)。旧窗口从菜单退役，保留类型供已有生产工具和验证代码调用。原有 `CurveAsset` 仍可载入，单曲线资产的 GUID 和枚举前两项保持不变。

新旧入口共用 `CurveBake.Bake`、`CatmullRomCurve` 和自动手柄 `BezierCurve`。新增 Polyline。烘焙点按段内参数分布，开放路径包含末点，闭合路径不重复首点，闭合总长计入回程段。旧 `CurveAsset.Sample` 仍按样本下标读取，等弧长、旋转和半径请通过 `CurvePath.Sample` 获取。
