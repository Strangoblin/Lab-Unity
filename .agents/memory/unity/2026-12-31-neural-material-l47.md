# L4.7 风格正交与散射法线

[说明与复跑](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [Metal 分量对照与离线反例](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L47/compare.html)

参照 [PBRToon 正背压缩](2026-12-17-pbrtoon-sharpness.md) 与 [补光半角向量排查](2026-12-17-pbrtoon-fill-light.md)。保留网格 N·V 解码，斜率和压缩只改散射方向查询，高光旋转仅作用于半角向量在高光轴上的投影。分类环境的散射按风格化响应计算球谐卷积权重，L4.7 示例开启，旧材质和原生探针不变。

Unity 6000.7.1f1，Apple M2 Metal。五预设扫描、两预设四种光照的隔离相机验证，六个控制项的非目标分量、组合与分组、DepthOnly 和 DepthNormals 最大差均为 0。默认 PC Renderer 重复十帧的最大范围约 0.0513，逐像素结论限于隔离渲染。离线 GGX 反例中错误压缩使峰位移动 52.8°。薄层正面压缩 0.9 时，阴天和摄影棚的散射积分误差从 12.96% 和 5.39% 降至 1.87% 和 2.47%。L4、L4.5、L4.6 连续回归通过。未验证真实角色、实际阴影和 GPU 增量耗时。
