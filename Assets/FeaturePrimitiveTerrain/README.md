# 特征基元地形 · 河谷

Unity 6000.5.7f1 / URP 17.5 的独立技术美术案例。取材于 Génevaux 等人的 *Terrain Modelling from Feature Primitives*（Computer Graphics Forum，2015，DOI 10.1111/cgf.12530），对应图 3 的构造树，以及 §4、§5.1、§5.2 的基元、混合与替换。

## 打开案例

1. 在 Unity 中打开 [River Valley.unity](River%20Valley.unity)，切换到 **Game** 视图查看河谷。
2. 选中层级中的 **Terrain Construction Tree**。在 Inspector 切换 **Stage** 即可对照地形生成的三个阶段，编辑模式下也会刷新。

| Stage | 画面 |
| --- | --- |
| Base | 只有低频起伏的底地形。 |
| Blend | 圆盘山体、线段山脊和图像基元与底地形按权重混合。 |
| Replace | 沿河道骨架切出河床，并在其上绘制水面。 |

## 手动编辑

在 **Scene** 视图里调整对象，**Game** 视图会显示重新生成的结果。建议用 **Replace** 查看完整效果，或用 **Blend** 单独查看山体和山脊。

| 选中对象 | 调整方法 |
| --- | --- |
| **Terrain Construction Tree → Uplands → 山体或山脊** | 用 Unity 的移动工具调整 X/Z 位置。拖动金色 **Radius** 和 **Height** 手柄调整影响范围和高度。山脊还有 **Ridge End** 手柄，可以调整走向和长度。Inspector 可调整基元类型、权重、粗糙度和噪声种子。 |
| **Terrain Construction Tree → River Spline** | 拖动青色控制点改变河道走向，也可以移动整个对象。展开子对象并调控制点的 **Position Y** 可以改变该点的水位。Inspector 可调整宽度、河床深度、岸高、过渡范围和宽度变化。 |
| **Terrain Construction Tree** | 在 **Base Terrain** 下调整基础海拔、坡度和起伏，在 **Resolution** 调每轴采样点数。 |

在 **Uplands** 内复制或停用山体即可比较不同布局。河道按 Hierarchy 中子对象的顺序经过控制点。可以在 Inspector 里用 **Append Control Point** 追加点，也可以在 Hierarchy 里调整顺序、复制或停用点。建议让河道保持连续且避免交叉，默认河道的两端延伸到采样范围外。

选中山体、山脊或 **River Spline**，向上拖动 Inspector 底部的 **Terrain Element** 分隔条，即可展开独立的三维预览。左键拖动旋转，滚轮缩放，双击恢复默认视角。**Height** 按高度着色，**Influence** 在同一个三维模型上显示混合或替换权重。选中根对象可以在 **Base Terrain** 预览区查看基础地形。

## 图像基元

打开 [Image Feature Valley.unity](Image%20Feature%20Valley.unity) 可以直接查看已放置的陨石坑。在已有河谷里，选中 **Terrain Construction Tree**，点击 Inspector 的 **Add Image Feature** 即可放置一个图像基元。也可以把 [Crater Image Feature.prefab](ImageFeatures/Crater%20Image%20Feature.prefab) 拖到构造树下，或者在其子对象上添加 **Terrain Image Feature** 组件。

- **Height Map** 的红通道定义高度。黑色对应图像对象在地形局部坐标中的 Y 值，白色在此基础上加 **Height Scale**。
- **Weight Map** 是可选遮罩。红通道为 0 的位置没有影响，其他位置由 **Weight** 和 **Edge Fade** 调节。导入自己的图时开启 **Read/Write**，并关闭 **sRGB**。
- 图像双线性采样后映射到 XZ 平面。用 Transform 平移、绕 Y 轴旋转和缩放，或在 **Size** 里调整尺寸。紫色边框显示覆盖范围，Inspector 底部的 **Terrain Element** 预览也适用于直接在 Project 面板选中的图像基元 Prefab。

示例的高度图为 16 位灰度，配有独立的权重图。图像基元在 **Blend** 和 **Replace** 阶段参与混合，更新时重新采样移动前后的覆盖区域。

## 局部采样

打开场景时按 **Resolution** 完整采样一次。编辑时网格仍保留同样的密度，采样范围则跟随改动：

- 山体和山脊更新移动前后的影响范围，避免旧位置留下地形。
- 拖动单个河道控制点时，更新变化的曲线段及周围河岸。调整整条河的横断面参数时，更新沿河区域。
- 采样区域按 16×16 个点成块标记。跨采样块边界的法线从缓存高度计算，地形沿用同一张网格，只上传受影响的顶点。

编辑时，高度和法线在工作线程分行并行求值，Unity 主线程提交顶点。一次运行一份更新，计算期间发生的后续拖动会合并到下一份更新，河床和水面同时提交。Unity Profiler 中可分别查看 `Feature Terrain.Sample Heights`、`Feature Terrain.Update Normals` 和 `Feature Terrain.Upload Mesh`。

修改全局底地形或切换 **Stage** 会重新采样全图。改变 **Resolution** 时，采样点和网格拓扑也会重新生成。实现位于 [FeatureTerrainGrid.cs](FeatureTerrainGrid.cs)。

## 构造树

```text
Replace
├── Blend
│   ├── Plain
│   ├── Upland × 8（圆盘山体与线段山脊）
│   └── Image（可添加的高度图基元）
└── River（由可编辑控制点采样的曲线骨架与横断面）
```

- 每个节点接受平面坐标 `(x, z)`，输出高度 `f` 和权重 `α`。山体与山脊用到点或线段的距离确定剖面高度与影响范围。归一化距离小于 1 时，Wyvill 衰减为 `(1 − t²)³`，范围外为 0。
- **Blend** 用 `Σ(αᵢfᵢ) / Σαᵢ` 计算高度，并返回 `Σαᵢ`。底地形提供全域权重。
- **Replace** 从最近的河道线段求横断面高度和局部权重，用 `(1 − αᵣ)fₐ + αᵣfᵣ` 替换高度，保留原地形的权重 `αₐ`。整个河床内侧用完整的替换权重，河岸向外逐渐过渡。水面沿同一条骨架铺设，河床和岸坡的深度遮挡确定可见的水线。

模型和运算符位于 [FeatureTerrainModel.cs](FeatureTerrainModel.cs)，采样与网格生成位于 [FeatureTerrainDemo.cs](FeatureTerrainDemo.cs)，Scene 手柄位于 [FeatureTerrainHandles.cs](Editor/FeatureTerrainHandles.cs)。案例用规则网格展示图 3 的建模流程。论文中其余运算符、连续 LOD 和基于 Lipschitz 界的球体追踪属于扩展部分。
