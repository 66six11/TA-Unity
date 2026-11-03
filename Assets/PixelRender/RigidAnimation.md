# 独立表现时钟与刚体姿态保持

`PixelAnimationClock` 只提供表现频率、当前表现帧编号和编辑态预览开关。它不修改渲染帧率、物理更新或 timeScale，也没有拖尾参数。

物体上的 `PixelRigidAnimation` 每个实际观察到的表现帧保存一次根节点 TRS，同一编号内保持该姿态。例如源姿态 1、2、3、4、5，可以显示为 1、3、5。渲染恢复采样姿态并通过 PixelSnapGroup 对齐其锚点，不修改场景 Transform。

切换采样率、时间倒退、换父节点、瞬移会重置姿态记录。支持刚体根节点；骨骼、独立子节点动画及被父节点剪切的根矩阵不在此记录范围。

该系统不依赖次级像素。关闭或移除 PixelSubpixelTrail 不影响姿态保持；关闭时钟不影响独立拖尾。两者可设置不同更新频率。

次级像素的组件与验证见 [SubpixelTrail.md](SubpixelTrail.md)。
