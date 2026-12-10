# Blender 5.4 像素渲染

在 Blender 的 `Preferences → Add-ons → Install from Disk` 安装 [ta_pixel_render.py](ta_pixel_render.py)，启用 **TA Pixel Render**。在 **Output Properties → TA Pixel Render** 点击 **Render Pixel Frame**，即可导出当前相机帧。也可以从 **Render** 菜单选择该命令，或按 `F3` 搜索。

使用 Eevee 或 Cycles，设置场景相机，输出格式选 PNG 或 OpenEXR。默认保存到工程旁的 `pixel_render/pixel_0001.png`，编号跟随当前帧。未保存的工程可以直接指定绝对目录。同一帧重新渲染会覆盖该文件。

## 实时预览

选择 **Eevee**，在 **Output Properties → TA Pixel Render** 点击 **Enable Live Preview**。当前工作区的 3D 视口会切到 **Rendered**，并启用视口合成器。拖动视角、变换物体或修改像素高度、描边、明度分档时，视口会更新。其他工作区的视口可以在着色下拉菜单里将 **Compositor** 设为 **Always**。

**Hard Edges in Preview** 默认开启。它将该场景的 Eevee 视口采样临时设为 1，并关闭时序重投影，减少像素化前的轮廓混色和移动残影。关闭该选项或退出预览时恢复原采样设置。单样本下随机阴影或反射可能更颗粒化，最终渲染仍使用场景的 Render Samples。

预览按视口尺寸计算整数倍率，使用当前视图层的 Depth、Position 和 Normal Pass。它在四个相邻像素中心做切平面和远近测试，单帧导出则按 **Information Scale** 逐段检查中间几何。细小轮廓和浅接缝可能略有差异。切换视图层后可重新启用预览，以便在新视图层启用所需 Pass。点击 **Disable Live Preview** 后移除预览效果并恢复它临时启用的 Pass。

## 参数

| 参数 | 作用 |
| --- | --- |
| Target Pixel Height | 用来选择最接近的整数放大倍数。实际像素格高度随输出尺寸变化。 |
| Information Scale | 单帧导出的表面采集倍率，默认 3。倍率越高，描边越能识别输出像素之间的细小几何，采集开销也越高。 |
| Connectivity Outline | 使用 Blender 的 Position 和 Normal Pass 检查上下左右的连通性，在离相机较远的一侧落描边。 |
| Connectivity Threshold | 切平面预测的深度误差容差，默认 0.05 Blender 单位。提高容差可减少在缓坡和浅接缝处的描边。 |
| Outline Tint / Solid Outline Color | 默认将近侧着色结果乘以线色，勾选纯色后直接使用线色。同一像素上的多条描边取平均。 |
| Luminance Steps per Stop | 按曝光档量化线性明度，保留 RGB 比例。设为 0 时关闭，可从 2–4 档试起。 |

采集使用活动视图层的 Combined Pass，抽取每格中央样本后做描边和明度量化，最后用最近邻整倍放大并居中裁到场景输出尺寸。网格向上取整时，采集宽高比可能与输出略有差异，像素块在两个方向保持同样的放大倍数。PNG 采用场景的色彩管理，透明底请开启 Film Transparent 并选择 RGBA 输出。

像素帧写入指定目录，Blender 的 Render Result 显示采集画面。采集期间临时旁路场景合成效果、视频序列、渲染区域和运动模糊。透明表面能否参与描边取决于引擎的 Position 和 Normal Pass，Eevee 的 Blended 表面只进入颜色等通道。光照和透明混合由 Blender 负责。当前范围为单帧像素化及描边，尚未移植 Unity 的延迟卡通光照、SSGI、LUT、玻璃边缘和拖尾。

实现参考 [Unity Pixel Render](../Assets/PixelRender/README.md) 和 [PixelConnectivityOutline.shader](../Assets/PixelRender/Resources/PixelConnectivityOutline.shader)。连通性算法沿用 [Sloane 的 MIT 许可](LICENSE.Sloane.txt)。
