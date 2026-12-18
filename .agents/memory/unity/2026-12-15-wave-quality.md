# Wave 焦散质量档

WaveFieldProvider 的 Performance 保留 Caustics Rebuilt，使用 Caustics Quality 和 Interaction Caustics Quality 分别选择全局与局部质量。Low、Medium、High 的图边长与网格格数为 128/64、256/128、512/256。两组默认 Medium。使用 FormerlySerializedAs 将旧网格值直接映射到档位，单独的旧分辨率不再生效。保留用户调整的 Technical 与 Artistic 顺序。

RenderScene 两组均保存为 256/128。WaterInteractionDemo 未显式保存旧档位，将使用新默认值。未写场景。使用 Unity 6000.3.14f1 的 Roslyn 和项目编译响应文件离线编译成功，已有 InteractionManager._rendererIndex 未使用警告。提取配置计算验证了 9 种组合，见 `tmp/sessions/2026-12-15-wave-quality/Check.cs`。编辑器未运行，未检查实时切档与反序列化。
