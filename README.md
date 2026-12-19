# Orion Engine

纯 C# 编写的 3D 游戏引擎 + 编辑器（Unity 风格）。渲染基于 **WebGPU（wgpu-native，经 Silk.NET 绑定）**，物理基于 **BEPUphysics v2**，拥有自研 **RenderGraph**、**WGSL 着色器系统与 Shader Graph 节点编辑器**、**资产管线（PNG/OBJ/glTF 2.0 骨骼模型与动画/morph 导入）**、**动画系统/动画编辑器**（四元数骨骼轨 + 状态机 + IK/重定向/Motion Matching + GPU 线性混合蒙皮与 Morph）和自研 **UI 库**。

![Editor](Screenshots/editor_scene.png)

> 上图：编辑器默认布局 —— 菜单栏 / 工具栏 / Hierarchy / Scene 视图（带网格、选中描边、坐标轴 Gizmo、实时阴影+SSAO+Bloom）/ Inspector / Project（GPU 渲染的材质与模型缩略图）/ Animation 面板（Clip 下拉、Dope Sheet、曲线编辑器）/ 状态栏。

![Play Mode](Screenshots/editor_play.png)

> 上图：Play 模式下 Game 视图与 Console 面板（物理刚体真实下落、Animator 驱动动画、时间轴实时采样）。

---

## 快速开始

环境：.NET 11 SDK（Windows x64，支持 Vulkan/DX12 的显卡）。

```bash
# 构建整个解决方案
dotnet build Orion.sln

# 启动编辑器（工作目录需为 E:\Live 或通过 --project 指定）
dotnet run --project src/Orion.Editor
```

首次启动会自动生成示例工程内容（`Assets/` 下的 PNG 贴图、OBJ 模型、PBR 材质、动画 Clip、`SampleScene.scene`），并触发真实的导入管线（生成 `.meta`、网格二进制缓存与 64×64 GPU 缩略图）。

命令行参数：

| 参数 | 说明 |
| --- | --- |
| `--project <dir>` | 指定工程根目录（默认取当前目录或向上查找 `Engine/`） |
| `--scene <relPath>` | 启动时打开的工程场景（默认使用 `ProjectSettings.json` 的 `defaultScene`，如 `--scene "Assets/Scenes/Sponza Atrium.scene"`） |
| `--capture <png>` | 渲染 N 帧后截取窗口客户区保存为 PNG 并退出（用于自动化验证） |
| `--frames <n>` | `--capture` 前等待的帧数（默认 50） |
| `--game` / `--console` / `--play` | 用于测试：直接切到 Game 视图 / Console 标签 / 启动即进入 Play 模式 |
| `--selftest` | 运行内置回归自测（场景 / 材质 / 动画剪辑三类 Undo-Redo 往返校验、采样器 WebGPU 校验、glTF 全 PBR 贴图导入 12 项、Shader Graph schema / Light 阶段 / render_mode / 几何模板 GPU 校验 12 项、R3 HDRI 解码 / Mip 链 / SH9 5 项，共 48 项，输出 `SELFTEST RESULT: PASS`） |
| `--render-test` | 渲染 Golden 截图回归：在 1280×720 下渲染四个固定场景（`pbr_showcase`：内嵌/外链 glTF PBR 贴图的球体/立方体/透明全息面板 + 聚光/点光/太阳；`orb_closeup`：`.glb` 内嵌贴图 torus knot 特写；`graph_stages`：R2 Shader Graph 场景；`lighting_studio`：R3 光影场景——`Studio.hdr` HDRI 天空 / SH9 漫反射 / 粗糙度镜面 IBL + 带立方阴影的暖色点光源（球/立方体/图材质镂空环在哑光地板上的 9-tap PCF 投影）+ 高度雾 + Khronos Neutral 色调映射），经 `ReadbackFinal` 回读帧缓冲，与 `Screenshots/render/<name>.png` 逐像素对比（`meanAbs ≤ 1.5` 且 `changed>24 ≤ 1.5%` 为通过，否则写出 `actual_<name>.png`），校验 4 个示例图的 forward + shadow/depth 模块均编译成功、`lighting_studio` 确实渲染 1 个点光阴影槽、对位移镂空球做一次 Scene 视图选区遮罩+描边渲染，并统计 WebGPU 校验错误；输出 `RENDERTEST RESULT: PASS/FAIL` |
| `--render-golden` | 与 `--render-test` 相同的两个场景，但把当前渲染结果写入 `Screenshots/render/<name>.png` 作为新的 Golden 基线 |
| `--gizmo-test` | 运行 Gizmo 端到端交互回归（合成鼠标输入驱动真实帧循环：悬停 → 拖拽 → 生效 → Undo；覆盖 Move/Rotate/Scale、动画物体预览暂停、场景点击拾取，以及**组件 Gizmos**（`ComponentGizmos.cs`）：Box 碰撞体 6 个面手柄拖拽（对侧固定、Center 跟随半量、Undo）、Sphere 半径手柄、Capsule 高度手柄（底盖固定、二次 Undo 移除测试组件）、点光源 Range 手柄、聚光灯 Range / 外角 / 内角手柄（内角 ≤ 外角）、Camera FOV / Far Clip 手柄、图标点击选中灯光、Gizmos 开关隐藏/恢复，共 60 项检查，输出 `GIZMOTEST RESULT: PASS`） |
| `--dock-test` | 运行停靠布局与场景相机端到端回归（拖标签合并/分屏、拖到自身内容区撕离为浮动窗口、拖出停靠区浮动、浮窗拖动、双击标题栏 / 右键菜单 Dock 停靠回主区、**最大化 Animation / Shader Graph 面板拖出与右键 Float/Dock 菜单**、**Animation / Shader Graph 打开时不再最大化而是停靠打开**、**关闭面板后按上次位置重开**（独立叶子分屏 / 共享标签组 / 浮动窗口矩形，经布局存取持久化）、分隔条拖拽、布局存取往返；RMB 原地旋转、Alt+LMB 环绕、MMB 平移、滚轮缩放、Hand 工具拖拽平移，输出 `DOCKTEST RESULT: PASS`，共 44 项检查） |
| `--resize-test` | 运行窗口连续缩放 / GPU 纹理泄漏回归（空闲与 10 次不同尺寸缩放期间校验存活纹理数与显存稳定、无校验错误，输出 `RESIZETEST RESULT: PASS`） |
| `--hierarchy-test` | 运行层级面板 + 资产选择/检查器端到端回归（合成鼠标/键盘驱动真实帧循环：折叠/展开、Alt+点击递归、单选/Ctrl/Shift 多选、Ctrl+A、F2 重命名+Undo、激活勾选、右键菜单复制/删除、拖拽改父级/排序/拖到根/非法拖放+Undo、搜索过滤与实时输入、键盘导航、场景折叠、粘贴到所选对象子级、滚轮与滚动条拖拽/轨道点击、多选 Gizmo 整体位移+Undo、Project 单击仅高亮/双击打开到 Inspector、点击 Inspector 的 Mesh/Material 槽定位按钮在 Project 面板 ping 定位、Inspector 下拉框（Tag/Layer）弹出选择、资产槽下拉选择（Material 选 Gold / None + Undo、Locate 行）、共 132 项检查，输出 `HIERTEST RESULT: PASS`） |
| `--demo-hierarchy <n>` | 层级面板视觉演示（`0` 搜索过滤高亮、`1` 右键上下文菜单、`2` 拖拽插入线、`3` 拖拽成为子级高亮、`4` 内联重命名、`5` 多选），配合 `--capture` 截图 |
| `--demo-project <n>` | Project 面板 / Inspector 资产选择演示（`0` 点击 Inspector 材质槽的 ◎ 定位按钮 → Project 面板激活并定位闪烁 Copper；`1` Project 单击 Gold 仅高亮；`2` Project 双击 Gold → Inspector 打开材质编辑器；`3` 点击 Inspector 的 Material 槽展开资产下拉选择列表），配合 `--capture` 截图 |
| `--input-test` | 真实输入路径回归：不再直接调用 `UIInput`，而是向编辑器窗口 `PostMessage` 真正的 Win32 鼠标/键盘消息（由 Silk.NET 在帧间派发，与物理键鼠时序一致）——覆盖真实鼠标移动/点击 Tag 下拉并选 Respawn、F2 重命名 + WM_CHAR 输入 + Enter 提交、材质贴图下拉选择并写回 `.mat`、Light Type 下拉选择、菜单栏 Help 下拉执行，输出 `INPUTTEST RESULT: PASS` |
| `--demo-dock-drag` | 演示模式：自动抓起 Animation 标签悬停在 Scene 面板上保持不放，配合 `--capture` 可截取"半透明面板幽灵跟随光标 + Visual Studio 风格五向停靠罗盘"效果（见 `Screenshots/dock_indicator.png`） |
| `--ui-test` | 编辑器体验 + 资产管线 + Shader Graph + glTF 骨骼动画回归（合成鼠标/键盘驱动真实帧循环，共 275 项检查）：Gizmo 视口裁剪、Play 切换到 Game 面板并在停止时恢复运行前场景/选中/标签页、禁用 Mesh Filter 不渲染不可拾取、工具栏 Layers 可见性菜单（无右上角 Layout/Play）、Tag/Layer 编辑与 Add Tag/Add Layer 对话框及持久化、专业拾色器（SV/色相/Alpha/预设/通道拖拽/Hex 编辑）、Inspector 整行折叠 + Transform 折叠、资产下拉缩略图、**编辑器样式设置**（字体滑条/数值框实时缩放全 UI 字号、强调色/选中色预设与拾色器、Reset、`EditorSettings.json` 存取往返）、**资产导入管线**（PNG 导入生成带 Mip 的 BC1 `.tex` 缓存与后端缓存键、纹理 Inspector 改压缩/类型/MaxSize/Mip/Wrap/Filter 后实时重导入为 RGBA8 / BC5 并刷新 GPU（缩略图与 Inspector 预览由导入产物解码重建：切到 Normal Map 后缩略图变为 BC5 蓝紫色法线图、Reset 后恢复 BC1 颜色图；**Filter 切到 Point / Bilinear 均不产生 WebGPU 校验错误且场景持续正常渲染**）、模型缩放与法线模式重导入 `.mesh`、动画曲线重采样烘焙、材质编辑器 Rendering Mode Cutout + Double Sided 落盘与渲染）、**Shader Graph**（创建 `.shadergraph`、默认图与属性、面板最大化与 GPU 校验、右键搜索添加节点/拖拽节点/端口接线/参数编辑/快捷键删除、Blackboard 属性增删改、**Fragment/Vertex 双阶段切换与顶点阶段连线编译**、**WGSL 编译代码预览**、**框选与多选整体拖动**、**Ctrl+C/V/X/D/A/S/F 与 Delete 快捷键**、Shader Inspector 创建材质、材质暴露属性编辑与 `graphProps` 落盘、图材质管线编译与渲染、Shader 下拉 Standard ↔ 图往返、编译错误上报与回退、Undo/Redo、Rim Glow 多阶段示例渲染校验、**R2 Light 阶段与 render_mode**（三阶段页签 Fragment/Vertex/Light、Light 阶段节点菜单过滤、添加 Light Color 节点拖线到 Light Output Diffuse 后生成 per-light cluster 循环代码并通过 GPU 校验、删除连线恢复内置 PBR 循环、Render Modes 侧栏控件、勾选 Unshaded 写入 `renderModes` 与 WGSL 常量、Culling 下拉选 Cull Front、取消后恢复默认 lit 着色器）、**双击 Project 中的 Shader Graph / 动画剪辑直接打开对应编辑器且无 Dock 枚举异常**、**glTF 2.0 骨骼模型与动画导入**（`RobotExpressive.glb` 合并为 7214 顶点 / 3 材质子网格的蒙皮网格、74 骨骼节点与 57 槽蒙皮调色板、权重归一化与手部多骨骼混合、14 个骨骼 `.anim` 剪辑抽取与确定性 GUID、SampleScene 机器人实例、GPU 蒙皮渲染无校验错误、双击骨骼剪辑打开骨骼时间轴并驱动骨骼旋转/位移、Running 位移轨、模型 Inspector 与 Instantiate、模型重导入后 GUID 稳定且仍以 GPU 蒙皮渲染、Play 模式 Idle 推进与停止恢复）），全程 0 条 WebGPU 校验错误；输出 `UITEST RESULT: PASS` |
| `--demo-ui <0..30>` | 体验更新视觉演示（配合 `--capture`）：`0` 拾色器、`1` Material 缩略图下拉、`2` Layers 菜单、`3` Play 模式 Game 视图、`4` New Tag 对话框、`5` 贴图缩略图下拉、`6` Editor Style 设置窗口（可叠加 `--style-font <10..16>` 与 `--style-accent <0..7>` 预览其它字号/主题色）、`7` 贴图导入设置 Inspector、`8` Unity 风格材质编辑器、`9` 模型导入设置 Inspector、`10` Shader Graph 编辑器（Fragment 阶段 + WGSL 代码预览）、`11` Shader Graph 材质 Inspector（场景金属球实时边缘光）、`12` Shader Graph 编辑器（Vertex 阶段 + WGSL 代码预览）、`13` 导入的 glTF 机器人在 Scene 视图跳 Dance（GPU 蒙皮）、`14` 骨骼剪辑动画面板（Running 的骨骼轨/关键帧/四元数曲线）、`15` glTF 模型资产 Inspector + Project 中抽取的动画剪辑、`16` 浮动 Animation 窗口悬空在场景上方、`17` 双击剪辑打开的 Animation 编辑器停靠在右下角（不最大化）、`18` 从资产打开的 Shader Graph 编辑器停靠为右下角标签、`19` 最大化的 Animator 编辑器（`RobotLocomotion.controller` 状态图 + 1D 混合树状态编辑）、`20` Animator 过渡/条件编辑（Any State → Jump）、`21` 从资产打开的 Animator 面板停靠在右下角（不最大化）、`22` 镜头拉远后的场景（验证阴影距离外平行光仍照亮场景）、`23` Camera Gizmo（侧视 Main Camera 视锥 + FOV / Far Clip 手柄）、`24` Spot Light Gizmo（Hero Spot 内外锥 + Range / 外角 / 内角手柄与标签）、`25` Point Light Gizmo（Amber Point Light 范围球 + Range 手柄）、`26` Box Collider Gizmo（Physics Crate 六面手柄）、`27` 编辑器中的 PBR 材质展示场景（`pbr_showcase`：glTF 全 PBR 贴图材质 + 聚光/点光/太阳 + 编辑器 UI）、`28` Shader Graph 编辑器 Light 阶段（`Custom Light` 图的 Surface Normal / Light Direction → 色阶漫反射链 → Light Output + Render Modes 侧栏 + WGSL 预览）、`29` 编辑器中的 R2 Shader Graph 展示场景（`graph_stages`：色阶光照球 / 自发光加色全息面板 / 位移镂空球 / 内翻球 + 编辑器 UI）、`30` 编辑器中的 R3 光影工作室场景（`lighting_studio`：HDRI 摄影棚环境 + 点光源立方阴影 + 高度雾 + Neutral 色调映射） |

### 编辑器交互

- **Scene 相机（Unity 风格自由视角）**：
  - `右键拖拽`：原地自由旋转视角（第一人称，不移动位置）；同时按住 `W/A/S/D` 前后左右飞行、`Q/E` 升降，`Shift` 加速。
  - `Alt + 左键拖拽`：围绕持久枢轴点环绕旋转；`Alt + 中键拖拽`：推拉镜头。
  - `中键拖拽`：平移视角（相机与枢轴一起移动）；`滚轮`：朝枢轴推拉缩放。
  - Hand 工具（工具栏第 4 个按钮）+ `左键拖拽`：平移场景视图（不触发拾取）。
  - 悬停 Scene 视图时按 `F`：聚焦选中物体（按包围盒自动适配距离与枢轴）。
- **Scene 视图拾取**：`左键` 点击物体选中（透视正确的鼠标射线 + 逐物体局部空间 OBB 精确求交，忽略相机位于其包围盒内的巨型物体），空白处取消选中；`Alt` / Hand 工具状态下不触发拾取。
- **变换 Gizmo**：选中物体后在 Scene 视图显示交互手柄——Move 为三轴箭头 + 中心平面自由移动方块；Rotate 为三轴圆环（切线方向拖拽旋转）；Scale 为三轴方块 + 中心等比缩放。支持工具栏的 **Center/Pivot**（手柄位于包围盒中心或轴心）与 **Local/Global**（本地/世界轴向）；鼠标射线与轴线用最近点参数化计算位移（Scale 按比例缩放对应轴），轴手柄优先于中心手柄；拖拽自动合并为一步 Undo。
- **组件 Gizmos（`ComponentGizmos.cs`，Scene 视图所见即所得编辑）**：
  - **图标**：所有启用的 Camera / Light 在场景中显示固定屏幕尺寸的徽标图标（相机、太阳-平行光、灯泡-点光/聚光，按灯光颜色着色），**左键点击图标即可选中该对象**（相机/灯光没有网格可拾取，图标是场景内选择它们的入口）；选中后图标放大高亮并在下方显示名称 + 关键参数标签（如 `Perspective · FOV 46° · Far 300`、`Spot · Range 18 · 54° / 26°`）。Scene 子工具栏的 **Gizmos** 按钮可整体开关组件 Gizmo（状态写入 `EditorLayout.json` 的 `gizmos`）。
  - **Camera**：选中后在场景中绘制 **视锥线框**（近/远裁剪矩形 + 四条棱，上边提亮；支持透视与正交），提供两个白色方形手柄：**FOV / Ortho Size** 手柄位于视锥上边（靠近相机），沿相机 Up 方向拖拽改视场角（带阻尼，5–150°；正交相机改 OrthographicSize）；**Far Clip** 手柄位于前向轴上（远裁剪面很大时自动夹取到视口内仍可见的位置并随距离放大拖拽比例），沿前向拖拽改远裁剪面。
  - **Light**：选中后——**Point** 绘制三向范围球线框（Range）+ 范围手柄（沿世界 Up 拖拽改 Range）；**Spot** 绘制外锥（外角 + 4 条母线 + 底圈）与内锥（内角底圈 + 对角线，半透明），提供 **Range**（前向轴）、**Outer Angle**（外圈径向）、**Inner Angle**（与外圈成 45° 的内圈径向）手柄，拖拽自动钳制（内角 ≤ 外角、外角 1–170°）；**Directional** 绘制沿光照方向的三条射线箭头（方向用 Rotate 工具旋转对象即可）。所有手柄悬停/拖拽时在光标旁显示实时数值气泡（`Range 8.86`、`Spot Angle 60.3°` 等）。
  - **Colliders**：所有活动对象的碰撞体始终绘制暗色线框（**Box / Sphere / Capsule / Mesh**——MeshCollider 用网格包围盒；Trigger 碰撞体用青色区分）；选中对象时其碰撞体线框高亮并出现编辑手柄——**Box** 六个面中心手柄（沿面法线拖拽改该轴 Size，对侧固定、Center 自动移动半个增量，非均匀缩放/旋转下换算到本地空间）、**Sphere** 半径手柄（本地 +X 方向）、**Capsule** 半径 + 顶部高度手柄（高度变化保持底盖固定，底盖与 Center 同步）。碰撞体手柄与移动轴重合时（例如未旋转球体的 +X 半径恰好在 X 轴箭头上）**手柄优先**，其余轴段仍可正常拖拽。
  - 全部手柄采用**相对轴拖拽**（按下时记录轴线参数，按世界空间位移增量修改属性），不跳变；拖拽期间持续以同一标签写入 Undo（`Edit Collider Size` / `Edit Collider Radius` / `Edit Collider Height` / `Edit Light Range` / `Edit Spot Angle` / `Edit Inner Spot Angle` / `Edit Camera FOV` / `Edit Camera Far Clip`），自动合并为一步；Inspector 同步显示最新值。Add Component 菜单补齐 **Capsule Collider**。
- **与动画预览协作**：对正在动画预览的对象拖拽 Gizmo 时，预览会自动暂停（不再每帧采样覆盖变换），物体停留在拖放位置并记入 Undo；再次拖动时间轴/播放/切换剪辑即恢复预览。
- **Undo / Redo**：`Ctrl+Z` 撤销、`Ctrl+Y`（或 `Ctrl+Shift+Z`）重做，Edit 菜单显示将撤销/重做的操作名。覆盖场景编辑（变换拖拽/Gizmo/增删对象/组件字段/赋材质等，基于场景快照自动差分）、材质资产（`.mat` 内容前后对比）与动画关键帧（`.anim` 内容前后对比），0.8s 内的连续操作自动合并，撤销后恢复选中对象与动画预览状态。
- **资产拖放**：从 Project 面板按住拖拽资产——拖 **Material** 到 Scene 视图中的物体或 Inspector 的 Material 槽可赋材质；拖 **Animation Clip** 到带 Animator 的物体可绑定剪辑并打开动画面板；拖 **Model** 到场景地面可直接生成对象；拖 **Texture** 到材质检查器的 Albedo/Normal/ORM 槽可指定贴图。拖拽时显示缩略图幽灵并拦截底层输入。
- **布局持久化**：面板宽度/高度、当前标签、工具与开关、工程目录、选中对象及动画面板状态在退出时写入 `Library/EditorLayout.json`，下次启动自动恢复（`Window → Reset Layout` 恢复默认）。
- **Hierarchy（Unity 风格层级面板，见下文专节）**。
- **Inspector（Unity 风格）**：数值框 **左右拖拽** 改值（`Shift` 精细调节），**单击**进入文本编辑；`双击` 直接编辑；向量/颜色/枚举/对象引用/布尔全部可编辑；材质资源可编辑 Albedo/Metallic/Smoothness/Emission/贴图槽（弹出贴图选择器）等，修改即时写回 `.mat` 并实时反映到场景。
  - **组件头整行可点击折叠**（点击标题栏任意空白处即可折叠/展开，不再只能点文字）；**Transform 同样可折叠**（多选检查器也支持）；头部保留启用勾选框（失活即停用组件，例如停用 Mesh Filter 后物体不再渲染/不再可拾取，也会从 Gizmo 包围盒中排除）与右侧移除 `×` 按钮。
  - **Tag / Layer** 在对象头下直接下拉编辑（支持 Undo 并由 `SyncUndoNow` 记录）；列表末尾提供 **`Add Tag...` / `Add Layer...`**，弹出小对话框输入名称即可新增并应用，标签/层表持久化到 `ProjectSettings/ProjectSettings.json`。
  - **专业拾色器**（点击颜色块弹出，见 `Screenshots/color_picker.png`）：饱和度/明度方块 + 色相条 + Alpha 条（棋盘格底 + 透明→不透明渐变）+ 当前/原始双色预览 + Hex 输入（`RRGGBB` / `RRGGBBAA`）+ R/G/B/A 通道数值（可拖拽/输入）+ 16 个预设色块；所有操作实时写回对象/材质，弹窗自动保持在窗口内（贴底自动向上翻转）。
  - **资产引用下拉（Mesh / Material / Controller / 贴图）** 每行显示 GPU 缩略图（无缩略图时回退为类型图标），见 `Screenshots/asset_picker_thumbnails.png`。
- **Unity 风格材质编辑器（双击 `.mat` 打开，见 `Screenshots/material_editor.png`）**：`Shader` 下拉（`Standard` + 项目内全部 `.shadergraph` Shader Graph 资产；选择图后显示 `Open Shader Graph` 按钮与该图的 **Exposed Properties**：Color / Float 滑条+数值框 / Vector2 / Texture2D 贴图槽，以及 Tiling/Offset；属性覆写以 `graphProps` / `graphTextures` 写入 `.mat`）、`Rendering Mode`（Opaque / Cutout / Transparent；Cutout 显示 Alpha Cutoff 滑条）、`Double Sided`；Standard 材质显示可折叠的 **Main Maps** 区块：Albedo（颜色 + 缩略图贴图槽）、Metallic / Smoothness（滑条 + 数值框）、Normal Map 槽 + Normal Scale、Occlusion（ORM: R=AO/G=Roughness/B=Metallic）槽 + Occlusion Strength、Emission 开关 + 颜色 + 强度、Tiling / Offset。渲染端真实支持三种渲染模式（Opaque 忽略 alpha、Cutout 按阈值 discard、Transparent 走混合通道）与 Double Sided（额外编译 Cull=None 的 PBR/阴影管线，WGSL 用 `front_facing` 翻转背面法线）；贴图采样（Wrap/Filter/Aniso）取自对应贴图的导入设置。所有修改即时写入 `.mat`、合并进 Undo 并即时反映到场景。
- **Shader Graph 节点着色器编辑器**（参考 Godot VisualShader 的分阶段函数设计，见 `Screenshots/shader_graph_editor.png` / `shader_graph_vertex.png`）：Shader 也是可复用资产（`Assets/Shaders/*.shadergraph` JSON，Project 面板显示节点图图标，双击或 `Assets ▸ Create Shader Graph` 打开）。工具栏只保留 **Fragment / Vertex 阶段标签**、**WGSL 代码预览开关**与编译状态；两个阶段各自拥有独立节点图并共享 Blackboard 暴露属性；输出节点改名为 **Fragment Output / Vertex Output**（所有输入都是可选的：未连接端口使用默认值，Graph Inspector 中逐项列出默认值说明）。画布支持 **框选（空白处左键拖拽）、Ctrl/Shift+点击多选、整体拖动多选节点、从输出端口拖到输入端口连线、右键搜索添加节点（自动聚焦搜索框、按阶段过滤可用节点）、右键节点菜单（Copy/Cut/Duplicate/Delete/Frame Selection）、MMB 平移、滚轮以光标为中心缩放（节点文字随缩放）、F / Shift+F 适配视图**；快捷键：`Ctrl+C/X/V/D` 复制/剪切/粘贴/复制副本、`Ctrl+A` 全选当前阶段、`Delete/Backspace` 删除、`Ctrl+S` 保存、`Ctrl+Z/Y` 撤销重做；右侧 Graph Inspector 编辑节点参数、属性设置与多选批量操作；底部 **WGSL 预览面板**实时显示展开后的编译结果（语法高亮、行号，自动定位到当前阶段的 `fn eval_vertex` / `fn eval_graph`，可滚动查看 Common）；编辑自动保存（并入 Undo/Redo）；Shader 资产 Inspector 可一键 `Create Material`。示例图 `Rim Glow`（Fragment：贴图底色 + Fresnel × 颜色 × `sin(Time)` 脉冲边缘光；Vertex：`Position += Normal * sin(Time * PulseSpeed) * WaveAmount` 呼吸波纹）随工程生成，材质 `Rim Glow.mat` 可直接拖到物体上（见 `Screenshots/shader_graph_material.png`）。
- **资产导入设置（类似 Unity Importer，见 `Screenshots/texture_import_settings.png` / `model_import_settings.png`）**：双击 Texture / Model / AnimationClip 后在 Inspector 顶部显示统计信息与可编辑的 **Import Settings**（设置写入资产 `.meta` 的 `settings` 节点，修改即触发重导入并刷新 GPU 缓存）：
  - **Texture**：源尺寸 / 导入结果（如 `512x512 BC1 (DXT1) sRGB · 8 mips`）/ 负载大小 / 当前后端压缩配置；`Texture Type`（Default Color / Normal Map / Linear Data / UI）、`Compression`（Automatic / None / BC1 / BC3 / BC4 / BC5）、`Max Size`、`Generate Mipmaps`、`Wrap Mode`（Repeat/Clamp/Mirror）、`Filter Mode`（Point/Bilinear/Trilinear）、`Aniso Level`（仅 Trilinear 生效：WebGPU 要求各向异性过滤时 mag/min/mipmap 全为 Linear，Bilinear/Point 自动按 1 处理）、`Reimport` / `Reset`。
  - **Model（OBJ）**：顶点/三角形/子网格/包围盒；`Scale Factor`、`Normals`（Import / Calculate）、`Tangents` 开关、`Reimport` / `Reset`——重新导入并重建 `.mesh` 缓存产物。
  - **AnimationClip**：时长/绑定/关键帧数/采样率/Loop；`Loop Time` 开关、`Resample Curves` + `Sample Rate`（24/30/60/120 fps）+ `Apply`（把曲线烘焙为线性关键帧，类似 Unity 的 Resample Curves）/ `Reset` / `Open in Animation Editor`。
- **Inspector 资产引用槽（Mesh / Material / Controller）—— 下拉选择 + 定位按钮**（见 `Screenshots/asset_picker.png`）：
  - **单击槽位**（图标 / 名称 / ▾ 箭头）打开**资产下拉选择列表**：顶部 `Locate '<当前资产>' in Project` 行动作、`None (...)` 行、以及按名称排序的全部可选资产（模型 / 材质 / 动画剪辑），当前值蓝色高亮并带 ✓；点击任意项即把该资产赋给组件（多选检查器则赋给所有选中对象的对应组件），支持 Undo；`None` 可清空槽位；列表靠近窗口底部时自动向上翻转。
  - **点击字段右侧的 ◎ 定位按钮**（或下拉列表第一行 `Locate … in Project`）：不切走 Inspector，而是在 Project 面板中"定位（Ping）"当前资产——自动激活 Project 标签、切到资产所在文件夹并清空搜索、滚动到资产所在单元并闪烁约 1.4 秒的琥珀色高亮框（见 `Screenshots/project_ping.png`）。
  - 仍然支持从 Project 面板把资产**直接拖到槽位**上赋值；贴图槽（Albedo/Normal/ORM Map）点击同样弹出贴图列表。
- **Project（资产面板）与 Inspector 分工**：
  - **单击**资产（材质 / 模型 / 贴图 / 动画 / 场景等）只在 Project 面板中高亮选中该单元（底部信息条显示完整路径与类型），**Inspector 保持原内容不变**；按住可直接拖拽资产。
  - **双击**资产才在 Inspector 中打开它的信息/编辑器：材质 → 材质检查器（Albedo/Metallic/Smoothness/贴图槽…）、模型 → 顶点/三角形/包围盒信息、贴图 → 尺寸与预览、动画剪辑 → 剪辑信息并在动画面板中打开、场景 → 加载该场景、文件夹 → 进入文件夹。
  - Inspector 打开资产后，在 Hierarchy / Scene 中点选任意 GameObject 即退出资产检查器并回到对象检查器。
- **Animation**：Clip 下拉切换；点击/拖拽 Dope Sheet 或曲线区移动红色播放头；选中关键帧（菱形/圆点）后可**拖拽改时间**（Dope Sheet）或**拖拽改时间与数值**（曲线区）；曲线区显示选中属性的 Hermite 曲线、切线控制柄、数值读数；`Play` 循环预览并实时驱动场景中的对象。
- **Play 模式**：工具栏中央的 播放 / 暂停 / 单步（右上角不再有重复的 Layout / Play 按钮，右上角仅保留可用的 **Layers** 场景可见性菜单）；进入 Play 时自动打开并切到 **Game 面板**（面板被关闭时也会重新打开）、用 BEPU 构建物理世界，`Scene.Update → Animator → Physics` 逐帧推进；停止后从运行前快照**完整恢复**场景对象、选中状态、动画预览与之前的标签页（回到 Scene）。
- **快捷键**：`Ctrl+S` 保存场景，`Ctrl+P` 播放/停止，`Ctrl+D` 复制选中对象，`Del` 删除选中对象，`F5` 刷新资产，`Ctrl+,` 打开/关闭编辑器样式设置。
- **编辑器样式设置（Editor Style / Preferences，见 `Screenshots/editor_style.png`）**：点击工具栏右上角的**齿轮**按钮（或 `Edit ▸ Preferences…`、`Ctrl+,`）打开浮动设置窗口，可拖动标题栏移动、`Esc` 或 `×`/`Close` 关闭；所有修改**实时生效**并自动保存到 `Library/EditorSettings.json`（下次启动恢复）：
  - **字体大小（Font Size，10–16 px，默认 12）**：滑条或数值框调整，通过 `Gui.TextScale` 统一缩放全编辑器所有文字（标题、菜单、层级、Inspector、Project、动画面板、弹窗等，按像素取整并重新栅格化字形）；设置窗口自身行高随字号增长，不会裁切文字。
  - **强调色（Accent Color）**：拾色器自定义或点击 8 个预设圆点（Unity Blue / Teal / Green / Amber / Orange / Red / Magenta / Violet）；即时作用于勾选框、输入框聚焦边、激活标签色条、层级拖拽指示、齿轮按钮等；点预设会同时派生一个协调的选中高亮色。
  - **选中高亮色（Selection Color）**：独立拾色器，作用于 Hierarchy/Project/菜单/资产下拉/动画面板等所有选中行。
  - **实时预览卡片**：展示选中行、强调条文字、Primary/Button 按钮、Toggle、数值框与滑条在当前位置样式下的样子；底部 `Reset to Defaults` 一键恢复默认。
- **Unity 风格 Dock 布局**（`DockLayout.cs`）：
  - 默认布局与 Unity Default 一致：左 Hierarchy ｜ 中上 Scene/Game 标签组 ｜ 右 Inspector ｜ 下 Project/Console 标签组 ｜ 右下 Animation；区域之间为可拖拽分隔条（按各子树最小尺寸约束）。
  - **拖拽标签（Visual Studio 风格）**：按住标签拖动超过阈值后，**整块面板以半透明窗口幽灵的形态"被拖出来"跟随光标移动**（标题栏 + 强调色条 + 内容骨架，鼠标按在标题栏的相对位置）；悬停到**其他**停靠面板上时，**在该面板正中心**弹出 **Visual Studio 风格五向停靠罗盘**——上/左/中/右/下 5 个带迷你窗口图标的圆角按钮（外框 + 对应方向填充）居中于目标面板；初始高亮按指针相对面板中心的方位自动选中，指针移到罗盘按钮上即可点选方向（罗盘会话期间目标面板保持不变）；松手后新面板落在罗盘中选中的方向：中央=加为该组标签，左/右/上/下=**50/50 平分**并落在对应那一半，同时目标面板该半区有淡蓝预览高亮。**不落在任何停靠目标上即成为浮动窗口（悬空）**：把标签拖到自身面板内容区、工具栏 / 状态栏 / 停靠区之外、或已有浮动窗口上，幽灵标题栏出现绿色 **Float** 徽标与 "Release to float" 提示，松手即脱离主停靠树成为独立的浮动窗口；在自身标签栏内松手（小幅误触）则取消拖动、保持停靠。
  - **像其他面板一样停靠打开，并回到"上次的位置"**：双击动画剪辑 / Shader Graph 资产、或点击 Inspector 里的 `Open` 按钮时，不再自动最大化占满整个编辑器——面板在停靠树中正常打开并激活（Animation 默认在右下角独立叶子，Shader Graph 首次打开为右下角与 Animation 同组的标签，与场景视图互不遮挡）；`Maximize` 仅由用户显式触发（双击标签或右键菜单 `Maximize`）。关闭面板时 `DockManager` 会记住它当时的位置（共享标签组的兄弟标签 + 标签顺序 / 独立叶子的分屏方向 + 比例 + 所在区域 / 浮动窗口矩形），之后再次打开（双击资产、`Window` 菜单、`Open` 按钮）会原样恢复到上次的位置；该记忆随停靠布局一起写入 `Library/EditorLayout.json`，重启后仍生效。`Reset Layout` 会清空记忆回到默认布局。
  - **最大化面板也能拖出**：双击标签或右键 `Maximize` 可临时最大化任意面板；按住其标签拖动超过阈值会立即还原停靠布局并开始拖动，可拖到其他面板停靠/分屏，也可拖到内容区 / 工具栏（或右键 `Float`）成为浮动窗口。
  - **标签右键菜单**（停靠与浮动标签均可）：`Float`（浮动）/ `Dock`（停靠回主区）、`Maximize` / `Restore`（最大化/还原）、`Close`；浮动窗口的空白标题栏右键同样弹出该菜单。
  - **浮动窗口**：拖动标题栏移动、右下角手柄缩放、标题栏右侧有**停靠按钮**（紧邻 `×`）与**双击标题栏**停靠回主区域、`×` 关闭、右键菜单 `Dock`；**把浮动窗口拖到某个面板的方向/中央同样会显示同样的半区指示并在松手时停靠进去**；拖到其他浮动窗口 / 空白处则保持浮动；浮动窗口绘制在最上层并**拦截其覆盖区域的鼠标输入**（下方场景/面板不会误响应）。
  - `×` 关闭标签（标签组空则自动折叠并回收空间）、**双击标签最大化/还原**、`Window` 菜单可勾选开关任意面板或 `Reset Layout` 恢复默认。
  - 停靠树、浮窗位置尺寸、当前标签、相机位置/朝向/枢轴距离一并持久化到 `Library/EditorLayout.json`（`--capture` 等自动化模式不写布局）。

---

### 层级面板（Hierarchy）

`PanelsHierarchy.cs` + `EditorApp.Hierarchy.cs` 完整重写了层级面板，对齐 Unity Hierarchy 的交互：

![Hierarchy drag](Screenshots/hierarchy_drag.png)

> 上图：把 Hover Cube 拖到 Material Showcase 行中央 —— 整行蓝色高亮表示"成为其子级"，光标旁显示拖拽徽标；在行上/下四分之一处则显示带端点圆点的插入线表示同级排序。

| 功能 | 行为 |
| --- | --- |
| 场景标题行 | 顶部 `SampleScene` 行：折叠箭头（收起/展开整棵树，也可双击）、场景图标、对象计数；右键菜单：Save Scene / New Scene / Open Sample Scene / Paste at Root / Create Empty / Expand All / Collapse All / Select All |
| 树形结构 | 每级 14px 缩进；有子级的行显示折叠箭头。**点击箭头**展开/收起；**`Alt` + 点击箭头**递归展开/收起整个子树；**双击行**切换折叠（叶子对象则聚焦到 Scene 视图）；工具栏 `+` 菜单或右键菜单里也有 Expand All / Collapse All |
| 图标 | 按对象类型/基础体形状区分的扁平线性图标：方盒/球/圆环/平面/圆柱线框、灯泡、相机、分组菱形、空物体菱形；失活对象变暗 |
| 选中 | 单击单选（同步到 Inspector 与 Scene 描边）；**`Ctrl` + 单击**增减单对象；**`Shift` + 单击**按当前可见顺序做区间选择（以最近一次单击为锚点）；`Ctrl+A` 全选可见对象；点击空白处取消选择；Scene 视图 `Ctrl`+点击同样支持多选。多选时 **Scene 视图为每个选中对象都渲染橙色轮廓描边**，**Gizmo 位于整个选区包围盒的中心**（Center 模式）或活动对象轴心（Pivot 模式） |
| 多选变换 | 拖动 Gizmo 时**所有选中对象一起变换**：Move 每个对象平移相同世界增量；Rotate 以 Gizmo 中心为轴整体旋转（位置绕中心公转 + 自身旋转）；Scale 以 Gizmo 中心为基准等比/单轴缩放选区（位置同步按比例展开）；跳过"父对象也在选区中"的子对象避免重复位移；整次拖拽合并为一步 Undo（`Move N objects`） |
| 多选检查器 | 选中多个对象时 Inspector 切换为 Unity 风格的多对象编辑：标题 **`N Objects selected`**（含 Duplicate / Delete 快捷按钮与名称预览）；**Transform** 显示活动对象数值，编辑时把世界位移/旋转增量/缩放比例应用到每个选中对象；下方列出**所有选中对象共有的组件**（如 Mesh Renderer、Sphere Collider…）以共享值方式编辑，任何修改同时写入每个对象的对应组件（标题右侧 `xN` 表示作用于 N 个对象，X 按钮从所有对象移除该组件）；不支持的组件类型给出提示 |
| 重命名 | `F2` 或右键 `Rename`：行内出现文本输入框（自动聚焦、全选位置在末尾），`Enter` / 点击别处提交，`Esc` 取消；改名进入 Undo |
| 拖拽重排 / 改父级 | 按住行拖动超过 5px：光标旁出现拖拽徽标。悬停到目标行**上/下四分之一**→ 显示蓝色插入线（端点带圆点），松手插入该对象之前/之后成为同级；悬停到行**中央 44%**→ 整行高亮，松手成为其最后一个子级（悬停折叠的父级约 0.5 秒会自动展开）；拖到**树底部空白区域**→ 移到场景根节点末尾并显示插入线；拖动多选中的任意一行会带着全部选中对象一起移动。移动保持世界变换（位置/旋转/缩放），**父级穿过自身后代等非法落点被拒绝**且不显示指示；拖到内容区顶部/底部 16px 内自动滚动；整次拖拽合并为一步 Undo |
| 激活开关 | 悬停或选中的行右侧显示勾选框（失活对象始终显示未勾选框），点击切换 `ActiveSelf`（影响渲染/物理/动画），失活对象及其子树在层级中变暗；右键菜单也有 Activate / Deactivate |
| 搜索过滤 | 工具栏搜索框（Unity 风格，带放大镜、占位符 `All`、清空 `×` 按钮）。**边输入边实时过滤**；支持空格分隔的多个词（AND）、`-词` 取反、`t:类型`（匹配任意组件类型名，如 `t:Light`、`t:MeshRenderer`、`t:Collider`、`t:empty`）、`tag:`、`layer:`，以及普通名称子串。结果保留匹配对象的祖先链；匹配的字符以黄色高亮；无结果时提示 "No objects match the search" |
| 右键上下文菜单 | Cut（`Ctrl+X`）/ Copy（`Ctrl+C`）/ **Paste（`Ctrl+V`，粘贴为所选对象的子级）** / Paste As Sibling（粘贴为紧随其后的同级）/ Duplicate（`Ctrl+D`）/ Rename（`F2`）/ Delete（`Del`）/ Create Empty / Create Empty Child / Create Cube Child / Create Sphere Child / Set as First Sibling / Set as Last Sibling / Activate·Deactivate / Expand All Children / Collapse All Children / Select Children / Select All Descendants / Frame Selected；靠近窗口底部时菜单自动向上翻转，超长时贴边 |
| 剪贴板 | 序列化 GameObject 子树（含全部组件与子对象）。**默认粘贴（`Ctrl+V` / Edit ▸ Paste / 右键 Paste）会把内容粘贴到当前选中 GameObject 的子级下**，没有选中任何对象时粘贴到场景根节点；`Paste As Sibling` 粘贴到与右键对象同级的位置；`Paste at Root` 固定粘贴到根。同父级下重名时自动追加 ` (1)`，否则保留原名；保持组件/子级并支持 Undo |
| 键盘导航 | 指针位于层级区域时：`↑/↓` 移动选择（`Shift` 扩展区间），`Home/End` 首尾，`→` 展开折叠的父级或进入第一个子级，`←` 收起已展开的父级或回到父对象，`Ctrl+A` 全选 |
| 滚动 | **滚轮滚动**（内容超出时右侧出现滚动条）；**拖动滚动条滑块**滚动、**点击轨道空白处**把滑块跳到指针处并继续拖动；自动滚动到当前选中/重命名对象（Scene 点选、键盘导航、粘贴、拖放后都能看到目标行）；拖拽行靠近上下边缘自动滚动 |
| 工具栏 `+` | Create Empty / Create Empty Child（有选中时）/ 3D Object：Cube、Sphere、Plane、Torus、Cylinder / Light：Directional、Point、Spot / Camera；新建对象自动展开父级并选中 |

![Hierarchy search](Screenshots/hierarchy_search.png)

> 上图：在搜索框输入 `ball` —— 实时筛出 8 个匹配对象及其父级 Material Showcase，`Ball` 子串黄色高亮，场景标题行显示当前可见行数。

![Hierarchy context menu](Screenshots/hierarchy_context_menu.png)

> 上图：右键 Hover Cube 弹出的上下文菜单（不可用项置灰，如无剪贴板时的 Paste / Paste As Sibling）。

![Hierarchy multi selection](Screenshots/hierarchy_multi.png)

> 上图：多选 4 个球后的效果 —— Hierarchy 多行高亮、Scene 视图中 4 个选中对象都有橙色轮廓描边且 Gizmo 位于选区中心、Inspector 进入 Unity 风格的多对象编辑（Transform + 共有组件 Mesh Filter / Mesh Renderer / Sphere Collider 共享编辑）。

## 工程结构

```
Orion.sln
├─ src/Orion.Core          数学库(Vector/Quaternion/Matrix4x4)、场景对象模型(GameObject/Component/Transform/Scene/SceneRaycast)、
│                          内置组件(Camera/Light/MeshRenderer/SkinnedMeshRenderer/Animator/IK·贴地·弹簧骨·布娃娃约束/Rigidbody/Collider…)、JSON 场景序列化、日志
├─ src/Orion.Assets        PNG 编解码(自研零依赖)、OBJ 导入器、glTF 2.0 导入器(GltfImporter：GLB/glTF 节点/蒙皮/材质/骨骼动画/morph targets)、
│                          ModelAsset(合并蒙皮网格+骨架+逆绑定矩阵+嵌入材质+morph 目标)、程序化基础网格、AssetDatabase(GUID/.meta/导入设置/按后端压缩的导入缓存)、
│                          TextureImporter(降采样/Mip 链/BC1-BC5 软件编码/`.tex` 产物)、ImportSettings(Texture/Model/Animation)
├─ src/Orion.Rendering     wgpu 封装(Gpu/GpuBuffer/GpuTexture/绑定组/管线构建器)、RenderGraph、WGSL 着色器库、
│                          SceneRenderer(全部渲染 Pass)、ThumbnailRenderer(GPU 缩略图+回读)
├─ src/Orion.Physics       BEPUphysics v2 封装(PhysicsWorld：组件→刚体/静态体、固定步长、位姿回写、冲量、物理射线 Raycast)
├─ src/Orion.AnimationCore 自研 OZZ 风格骨骼动画库(独立于场景/资产)：Skeleton、LocalPose/ModelPose、离线烘焙压缩(AnimationBuilder，
│                          固定帧率 + 四元数 32bit smallest-three + 平移/缩放 int16 范围量化 + 静态轨道裁剪)、零分配采样(SamplingJob)、
│                          LocalToModel/ModelToLocal、姿态混合(覆盖/叠加/掩码/归一化/分层)、TwoBoneIKJob、AimIKJob/LookAtIKJob、
│                          FabrikJob 多骨 IK、PoseRetargeter/SkeletonRetargetMap 重定向、MotionMatchingDatabase(特征/搜索)、
│                          压缩剪辑二进制序列化(AnimationBinary：ORAC magic + 源/骨架 stamp 校验)
├─ src/Orion.Animation     引擎动画运行时：姿态缓冲与混合、AnimatorRuntime(单剪辑 / Animator Controller)、AnimationSystem(可选并行/动画LOD)、BlendTree1D；
│                          SkeletalRig(骨架路径映射/编译缓存/通道回写)、SkeletalClipCompiler/SkeletalClipPlayer、SkeletalClipCache
│                          (Library/Artifacts/AnimCache/*.animc 磁盘缓存)、AnimatorControllerRuntime(多层状态机 + 遮罩 + 后处理钩子)、
│                          RootMotion/事件帧派发、IKConstraintSolver(TwoBone/LookAt/MultiBone FABRIK/FootGrounder 贴地/SpringBone/Ragdoll 后处理)、
│                          SkeletalRetargeter、MotionMatchingPlayer、MorphTrackApplier
├─ tests/Orion.AnimationCore.Tests  核心库 + 引擎适配测试与性能基准(226 项，dotnet run --project tests/Orion.AnimationCore.Tests -c Release)
├─ src/Orion.UI            自研 UI 库：FontAtlas(stb_truetype)、UIDrawList(SDF 批处理)、UIInput、UIRenderer(WebGPU)
│                          与控件集 Gui(Button/Toggle/FloatField/Vec3Field/ColorField/TextField/Dropdown/ScrollView/Popup…)
├─ src/Orion.Editor        编辑器：窗口/输入循环、Scene 相机与拾取、Play 模式、全部面板与主题/矢量图标、截图工具
├─ Engine/Shaders          WGSL 着色器：Common / Standard(PBR+GPU蒙皮+Morph) / GraphPBR(Shader Graph 模板) / Shadow / DepthOnly / SelectionMask / Cluster(计算) /
│                          SSAO(+Blur/Apply) / Skybox / Grid / BloomDown / BloomUp / Tonemap / Fxaa / Thumb / UI
├─ Assets/                 示例工程资产（自动生成）+ 每个资产对应的 .meta
├─ Library/                导入缓存、网格二进制 Artifact、PNG 缩略图
├─ ProjectSettings/        ProjectSettings.json（工程名、默认场景等）
└─ Screenshots/            验证截图
```

第三方依赖（全部经 NuGet）：

| 包 | 用途 |
| --- | --- |
| `Silk.NET.WebGPU` / `Silk.NET.WebGPU.Native.WGPU` | WebGPU 绑定 + wgpu-native 原生库 |
| `Silk.NET.Windowing` / `Silk.NET.Input` | 窗口、鼠标键盘输入 |
| `BepuPhysics 2.4.0` | 物理模拟 |
| `StbTrueTypeSharp` | TTF 字形栅格化（UI 字体图集） |

> 说明：随包发布的 wgpu-native 构建中 `wgpuInstanceProcessEvents`/`wgpuDevicePoll` 等旧轮询入口为未实现桩，引擎通过 `DllImport("wgpu_native")` 直接调用 `wgpuDevicePoll` 驱动映射回调，并据此实现纹理/缓冲回读（缩略图、调试读回）。

---

## 渲染系统

### 1. WebGPU 封装与着色器

- `Gpu` 负责实例/适配器/设备/队列/交换链初始化，统一开启校验错误作用域（`PushErrorScope/PopErrorScope`），所有管线/绑定组创建失败都会带名字打到 Console。
- **自定义 WGSL 着色器工作流**：`Engine/Shaders/*.wgsl` 为纯 WGSL，支持 `#include "Common.wgsl"`（`ShaderLibrary` 递归展开并去重，`ExpandText` 可展开任意生成的 WGSL），入口点按约定命名（`vs_main/fs_main`，变体如 `fs_prefilter/fs_down/fs_up`），在运行时编译为 `ShaderModule` 并缓存。
- **Shader Graph（多阶段节点着色器）**：`Orion.Core/Assets/ShaderGraphModels.cs / ShaderGraphLibrary.cs / ShaderGraphCompiler.cs` 定义图数据（暴露属性 + 带 `stage` 的节点 + 同阶段连线）、按阶段可用的节点库（`AllowVertex/AllowFragment`；Vertex 阶段提供 `Vertex Position/Normal/UV` 输入，Fragment 阶段提供 `UV/World Position/World Normal/View Direction/Object Tint/Fresnel`，数学/常量/Property/Sample Texture 节点两阶段通用）与 WGSL 编译器：分别从 **Fragment Output / Vertex Output** 反向拓扑求值，生成直线 WGSL 注入 `Engine/Shaders/GraphPBR.wgsl` 的 `//@@GRAPH_CODE@@`（`eval_graph`，输出 PBR 表面）与 `//@@VERTEX_CODE@@`（`eval_vertex`，输出对象空间 Position / Normal / UV，由 `vs_main` 变换到世界空间；顶点阶段纹理采样使用 `textureSampleLevel(…, 0.0)`）；未连接输出节点时自动生成直通赋值，跨阶段连线/阶段不支持的节点由编译器报错。端口类型 Float/Vec2/Vec3/Vec4 自动提升。图属性最多 16 个数值/颜色/向量（写入材质 UBO 偏移 80 的 `custom[16]`，材质 UBO 512 字节）+ 3 个 Texture2D（绑定到材质贴图槽 1–3，采样器来自对应贴图导入设置；`LMaterial` 可见性为 Vertex|Fragment 以便顶点阶段读取属性/贴图）；Color 属性/常量在编辑器按 sRGB 取色、上传时转线性。`SceneRenderer` 为每个图编译 1 个 WGSL 模块与 4 条 PBR 管线（Opaque/Transparent × 单/双面），保存图或撤销即失效旧管线与材质缓存并热重载；图编译失败时回退 Standard 渲染并把错误显示在编辑器与 Console。`.shadergraph` JSON 资产由 `AssetDatabase` 管理（`LoadShaderGraph/SaveShaderGraph/CreateShaderGraph`，`ImportCache` 通知 `Imported` 使渲染器失效）。
- 绑定约定（`Standard.wgsl`）：`group0` 帧常量 + 光源/聚类 Buffer，`group1` 材质（UBO + Albedo/Normal/ORM 贴图 + 采样器），`group2` 逐物体动态 UBO（256 字节对齐，`HasDynamicOffset`），`group3` 阴影级联深度图 + 比较采样器。

### 2. RenderGraph（`Orion.Rendering/Graph/RenderGraph.cs`）

Unity 风格声明式渲染图：

- Pass 通过 `RenderGraphBuilder` 声明：`CreateTexture/DeclareTexture`、`SetRenderAttachment(slot, LoadOp, StoreOp, Clear)`、`SetDepthAttachment(..., readOnly)`、`UseTexture`、`SetRenderFunc(ctx => …)` / `SetComputeFunc`，上下文暴露 `Encoder / View(handle) / Texture(handle) / Width/Height`。
- 编译阶段：① **Pass 裁剪**（从输出/Persistent 资源反向传播引用计数，未被消费的 Pass 自动剔除）；② **资源生命周期分析**（FirstUse/LastUse）；③ 按生命周期从**纹理池**复用/别名化瞬态纹理；Persistent 资源单独分配为图输出。
- 执行阶段：按 Pass 顺序在单个 `CommandEncoder` 内录制，自动构建 RenderPass/ComputePass 编码器、结束并释放；每个光栅 Pass 带独立错误作用域，校验错误自动附带 Pass 名称。
- `RenderGraph.TrimPool()` 可在需要时回收池。

### 3. 现代 Forward+ 管线（`SceneRenderer.RenderView` 按顺序组装）

| # | Pass | 说明 |
| --- | --- | --- |
| 1 | `ClusterLightCulling`（Compute） | 16×9×24 聚类网格，每线程一个 Cluster：由 `invViewProj` 反投影 8 角点得到保守世界 AABB，与光源球求交，写入计数/索引 Buffer（最多 32 灯/Cluster） |
| 2 | `Shadow Cascade 0..3` ×4 | 方向光 4 级联（对数/线性混合切分、按级联视锥拟合正交投影）；每级联独立 Depth32 贴图 + 动态偏移阴影 UBO；仅绘制 `CastShadows` 且通过级联视锥剔除的物体 |
| 2b | `SpotShadow 0..N`（N≤4） | 聚光灯实时阴影：每个开启 `CastShadows` 的 Spot Light 分配一个 1024² Depth32 阴影槽（透视投影，FOV=SpotAngle，远平面=Range），独立 UBO 槽与级联相同的深度管线；PBR 片元在聚光分支按 `SpotParams.w` 槽位做 3×3 PCF 比较（示例场景的 Hero Spot 已开启，在地面投射出球体/圆环阴影） |
| 2d | `DepthPrepass` → `HiZBase` → `HiZDown1..4` → `HiZOcclusion`（R5，Compute） | 深度预通道写入场景深度（带微小正深度偏移）；`HiZDepth/HiZDown` 计算着色器线性化并构建 5 级 Rgba16float 最大深度金字塔；`HiZOcclusion` 用对象包围球做保守遮挡测试，把被遮挡槽位的间接绘制参数 `instanceCount` 置 0 |
| 3 | `ForwardOpaque` | 前向 PBR（GGX + Smith + Schlick，metallic/roughness，法线贴图 TBN，ORM 贴图，自发光，指数雾，HDRI SH9+反射 IBL 或程序化天空近似）；片元内按聚类查找光源；4 级联 PCF 3×3 软阴影 + 聚光灯/点光立方阴影；静态标准不透明物体通过 `DrawIndexedIndirect` 绘制（支持自动实例化与 Hi-Z 剔除），写入场景深度 |
| 4c | `Decals`（R6） | 贴花投影体：绘制贴花单位立方体，片元读取场景深度重建世界坐标，局部空间裁剪后采样贴图并以 Alpha 混合叠加到 HDR |
| 4 | `SSAO` → `SSAOBlur` → `SSAOApply` | **GTAO 风格地平线环境光遮蔽**：由不透明深度重建视空间位置/法线，4 个 45° 屏幕空间切片 × 每侧 6 步采样，逐切片积分两侧最大仰角余弦（`1 - cos(h)`）得到遮蔽，5×5 二项式模糊，独立合成 Pass 乘入 HDR 颜色 |
| 4b | `SSR`（可选） | 屏幕空间反射：深度重建法线与 Fresnel（0.04 + 0.50·(1-N·V)^5），视空间反射射线沿屏幕步进 + 4 次二分细化，边缘/距离渐隐后叠加到不透明 HDR（`RenderSettings.Ssr/SsrIntensity/SsrMaxDistance/SsrSteps/SsrThickness`） |
| 4d | `SSR` 之后 `Skybox` 之后 `Particles`（R6） | 解析式 GPU 粒子（`Particle.wgsl` 每实例自行计算出生时间/随机方向/重力抛物线/公告板），加色或 Alpha 混合；`PostGraph` 自定义全屏后处理图（`shaderType: post`）。Skybox 在绑定 Sky 图时使用 `SkyGraph.wgsl`（并可捕获为 IBL 环境） |
| 5 | `ForwardTransparent` | 透明物体按相机距离排序、Alpha 混合、不写深度；复用同一 PBR 管线变体 |
| 6 | `Skybox` | 全屏三角形程序化大气渐变 + 太阳光盘/光晕，深度 `LessEqual` 测试 |
| 7 | `EditorGrid`（场景视图） | 世界 XZ 平面无限网格，基于 `fwidth` 的抗锯齿线条与距离淡出，受深度遮挡、预乘混合 |
| 8 | `TAA`（可选） | 时间抗锯齿：相机投影加入 Halton(2,3) 亚像素抖动；用 `invViewProj` 重建世界坐标 → `prevViewProj` 重投影历史帧，3×3 当前邻域 clamp 抑制拖影，`TaaBlend` 控制历史权重；每视图独立 HDR 历史纹理，尺寸变化/重新开启自动 reset（无逐物体运动矢量） |
| 8a | `Bloom`（Prefilter + Down×4 + Up×4） | 13-tap 降采样 + 软阈值预过滤；9-tap 帐篷滤波**加法**上采样逐级叠加，上采样每级能量衰减 0.5（能量守恒归一化），最终取半分辨率结果 |
| 8b | `AutoExposureHistogram` → `AutoExposureAdapt`（Compute，可选） | 64-bin log2 亮度直方图（32×18 个 16×16 采样瓦片，每瓦片共享内存原子直方图）；Adapt 归约 576 瓦片求几何平均亮度，`target = clamp(key / avgLum, min, max)`，按 `exp(-dt·speed)` 做时间平滑写入持久 state buffer；Tonemap 直接读取曝光倍率 |
| 9 | `Tonemap` | HDR + Bloom 合成 → 曝光（× 自动曝光倍率）→ ACES Filmic / Khronos PBR Neutral / Reinhard（`TonemapMode`）→ 饱和度/对比度/白平衡 → **3D LUT**（`.cube` 解析为 N×N 宽 × N 高的 2D 条带，手动三线性采样，`LutGuid/LutIntensity`）→ 暗角 → sRGB LDR；`DebugView>0` 时旁路曝光/调色直接输出材质调试通道 |
| 10 | `FXAA` | 感知对比度 FXAA 3.11 简化版 → 最终输出纹理（供 Scene/Game 视图显示） |

其他：视锥剔除（Gribm-Hartmann 平面 + 包围球）、透明排序、材质/管线按哈希缓存、网格与贴图 GPU 缓存、逐帧临时绑定组延迟释放（下帧开头统一 Release）。

渲染设置（`RenderSettings`）可按视图覆盖：阴影分辨率/距离/级联数/强度、环境光、雾密度（含解析高度雾）、HDRI 环境 GUID/强度/旋转、色调映射模式、SSAO 半径/强度/偏置、Bloom 阈值/强度、曝光/对比度/饱和度/暗角、TAA、自动曝光、SSR、3D LUT、Rendering Debugger 视图（1 Albedo/2 Normal/3 Roughness/4 Metallic/5 AO/6 Emission/7 Lighting Only，Standard 与 GraphPBR 片元均支持）、网格开关等。场景级选项（环境/雾/色调映射/TAA/自动曝光/SSR/LUT）保存在 `Scene.Lighting` 并随 `.scene` 的 `lighting` 字段序列化。编辑器 Scene 视图与 Game 视图各有一套独立 GPU 状态（Frame/Lights/Cluster/Object/Params Buffer 与绑定组），互不干扰。

### 4. 变换/矩阵约定

沿用 Unity 风格的左手式世界（X 右 Y 上 Z 前）、`Quaternion.Euler` 为 ZXY 顺序、`Matrix4x4` 列主序存储直接上传 WGSL；相机投影采用右手视图 + `[0,1]` 深度（WebGPU 约定）。因网格绕序按"外侧逆时针"构造，管线统一使用 `FrontFace.CW` 以匹配 WebGPU 的 Y-up NDC。

---

## 资产管线（`Orion.Assets`）

- **AssetDatabase**：扫描 `Assets/`，每个文件/文件夹对应 `.meta`（JSON，含 `guid`）；`Library/ImportCache.json` 记录 mtime/size，仅对变更资源重新导入；`Refreshed/Imported` 事件；`Library/Artifacts/<guid>.mesh` 存导入后的二进制网格，`Library/Thumbnails/<guid>.png` 存缩略图。
- **Texture 导入**：自研 `PngCodec`（无第三方依赖：支持 8bit RGB/RGBA/Gray/GrayAlpha 解码、滤波 0–4、tRNS/PLTE；编码使用 Sub 滤波 + Deflate + zlib/Adler32/CRC32）；导入时生成 64×64 缩略图。
- **Model 导入**：自研 `ObjImporter`（v/vt/vn/f、负索引、多边形扇形三角化、o/g 子网格、缺失法线自动重算、切线空间计算）；`MeshData` 还提供 Cube/Plane/Sphere/Torus/Cylinder 程序化生成（示例工程据此写出真实 OBJ 再走导入流程）。网格二进制产物升级为版本 3：`Vertex` 80 字节 = 位置/法线/切线/UV（48B）+ 4 个关节索引（`Joints`）+ 4 个归一化权重（`Weights`），`SubMesh` 增加 `MaterialIndex`，并追加 morph targets（`MorphTarget{Name, PositionDeltas, NormalDeltas}`，兼容读版本 2）。
- **glTF 2.0 骨骼模型 + 动画导入（`.glb` / `.gltf`）**：自研 `GltfImporter`（无第三方库）：解析 GLB 二进制块或 JSON（含 data: URI / 外部 .bin），读取节点层级（matrix 或 TRS，支持负缩放分解）、带步长/归一化的 accessor、三角网格多 primitive 与材质、蒙皮（`JOINTS_0` / `WEIGHTS_0`，权重自动归一化——兼容 FBX2glTF 写出的非归一化权重）与逆绑定矩阵、morph targets（`primitives[].targets` 的 POSITION/NORMAL delta，按 `extras.targetNames` 命名并全局合并，缺失目标的 primitive 顶点补零）、以及骨骼动画通道（translation / rotation / scale，LINEAR / STEP / CUBICSPLINE）与 morph 权重通道（`weights` → `AnimationClipData.MorphTracks`）。所有网格节点合并为一个**蒙皮网格**：顶点烘焙到模型根空间（法线用逆转置），刚性部件按所属节点绑定到单骨骼、蒙皮部件按权重混合；按材质合并为子网格（RobotExpressive 14 个网格 → 1 个蒙皮网格 / 3 个子网格）。骨架保存为深度优先 pre-order 的 74 个 `SkeletonBone`（局部 TRS + 模型空间 `InverseBind = inverse(bindWorld)` + `BindIndex` 调色板槽）；蒙皮调色板槽 = 所有 skin 关节 ∪ 所有网格节点（共 57 槽，≤ 128）。几何/骨架/嵌入材质/morph 目标写入 `Library/Artifacts/<guid>.model`（版本 2，元数据 JSON + 网格二进制）；`AssetDatabase.LoadModel / LoadMesh`（glTF 的 `LoadMesh` 返回绑定姿势合并网格，用于 GPU 缩略图）。
- **动画剪辑抽取**：每个 glTF 动画生成为模型目录 `Animations/` 下的独立 `.anim` 资产（`skeletonTracks`: `path`（相对 `Skeleton` 根的骨骼路径）/ `target`（translation/rotation/scale）/ `interp` / `times` / `values`，四元数 xyzw）。GUID 由 `MD5("orion-clip:" + modelGuid + ":" + clipName)` 确定性派生并写入 `.meta` 的 `generatedBy`，重导入/改导入设置后场景引用保持有效；文件名冲突时自动加模型名前缀，过期的生成剪辑在重导入时清理；`Refresh()` 检测到导入器生成新文件时自动二次扫描。贴图与非三角图元不导入（警告）；morph 权重通道导入为 `AnimationClipData.MorphTracks`（按目标名称的时间/权重曲线），仅含 morph 轨道的剪辑同样保留。
- **GPU 缩略图**：`ThumbnailRenderer` 用专用 `Thumb.wgsl`（单方向光 PBR + 简易棚拍环境反射，金属材质可读）离屏渲染 64×64 到 sRGB 纹理，`CopyTextureToBuffer + wgpuDevicePoll` 回读像素写入 PNG。模型用中性"黏土"材质、材质用球体预览；材质缩略图在全部资产扫描完成后重生成以拿到贴图。
- **资产类型**：Texture / Model / Material / AnimationClip / Scene / Shader / Controller 等；材质与动画均为可读 JSON，引用贴图/网格使用 GUID。

---

## 物理（`Orion.Physics`）

- `PhysicsWorld`：`Build(Scene)` 遍历带 `Collider` 的对象——有 `Rigidbody` 的创建动态/运动学 `Body`（`Box/Sphere/Capsule/ConvexHull`，按质量计算惯性），无刚体的创建 `Static`；`MeshCollider` 以顶点云构建 `ConvexHull`；每帧把 `Rigidbody` 属性（重力、运动学）与变换同步进 BEPU；`Step` 用 1/60 固定步长累加器步进（最多 4 子步）并把唤醒刚体的位姿写回 `Transform`。`ApplyImpulse` 供交互使用。`Raycast(origin, direction, maxDistance, out RaycastHit hit, filter, layerMask)` 基于 BEPU `Simulation.RayCast` + `IRayHitHandler` 返回最近命中（`GameObject` / `Point` / `Normal` / `Distance`），通过碰撞体↔对象映射覆盖静态、动态与运动学碰撞体，支持 `filter` 与层掩码。
- 示例场景地面带 `BoxCollider`，Play 模式下两个物理道具（木箱与球）会下落并停在地面上。

## 动画（`Orion.Animation` + 编辑器面板）

- 数据模型：`AnimationCurve`（Smooth/Hermite、Linear、Constant 关键帧，支持切线、自动平滑、导数求值）、`AnimationBinding`（相对 Animator 根的路径 + 9 种属性：localPosition/localEulerAngles/localScale 各轴）、`AnimationClipData`（JSON `.anim`，可同时携带编辑器曲线 `bindings` 与导入的骨骼轨 `skeletonTracks`）。`SkeletonTrack` 支持 LINEAR（旋转用四元数 Slerp）、STEP 与 CUBICSPLINE（Hermite + 归一化），`Length` 同时统计两类通道；`MorphTracks`（`MorphTrack{Target, Times, Values, Length, Evaluate(time)}`）保存导入的 morph 权重曲线。
- **骨骼动画核心库（`Orion.AnimationCore`，自研 OZZ 风格库，仅依赖 `Orion.Core` 数学类型）**：
  - **离线烘焙/压缩（`AnimationBuilder`）**：输入 `RawAnimation`（按关节组织的通道 + 采样委托，可包装任意关键帧求值器）→ 以固定帧率重采样（默认 30Hz，引擎按剪辑采样率 24/30/60 等钳制到 15..120）→ 旋转编码为 32bit smallest-three 四元数（4B/key，最大分量省略由单位长度重建，精度约 0.08°）、平移/缩放按通道 min/extent 做 uint16 范围量化（6B/key）→ 全常量通道折叠为 1 个 key，首尾静态帧裁剪到变化区间（保留变化前一帧与尾段起始帧，采样结果与原始一致、不跳变）。所有通道共用同一帧网格，采样时帧索引 O(1) 计算，无需二分查找。
  - **运行时作业**：`SamplingJob` 采样压缩剪辑到调用方持有的 `LocalPose`（零分配、只写有轨道的关节）；`LocalToModelJob` 单次线性遍历算模型空间 TRS/矩阵（要求骨架 pre-order，父子关系校验），`ModelToLocalJob` 逆变换（支持 IK 后回写）；`PoseBlender` 提供 `Blend`（位置/缩放 lerp + 旋转最短路径 slerp）、`MixNormalized`（任意多剪辑按权重归一化混合，等价交叉淡化/混合树）、`Add`/`MakeAdditive`（叠加差值姿态）、`BlendLayers`（基础覆盖层 + 掩码覆盖层 + 叠加层）；`TwoBoneIKJob`（解析双骨 IK，极向量控制膝/肘朝向、目标超限自动夹取、权重平滑目标、末端及子树刚性跟随）、`AimIKJob`（前向轴对准目标，可选极向量控制 roll）、`LookAtIKJob`、`FabrikJob`（任意长度骨链 FABRIK：沿父链构建、超距伸直、前后迭代保持骨长、权重混合、末端子树刚性跟随）。
  - **重定向与 Motion Matching（v0.17）**：`SkeletonRetargetMap.BuildByName(source, target, overrides)` 按骨骼名映射源→目标（显式 override 优先，无效 override 清除映射）；`PoseRetargeter.Retarget(sourceLocal, targetOut)` 传递 rest-pose 相对模型空间旋转 delta（`srcPoseModel · inv(srcRestModel) · targetRestModel`），平移 delta 按 `TranslationScale`（默认目标/源 rest 高度比）缩放；`MotionMatchingConfig`（`FeatureJointNames`、姿态/速度/轨迹权重、`VelocityHorizon`、`TrajectorySteps`、`SampleRate`、`BlendDuration`、`WrapClips`、`SwitchThreshold`、`ContinuityWeight`）、`MotionMatchingDatabase.Build/Search/BuildQuery`（特征 = 关键关节相对根局部位置/骨架高度 + 根速度 + 未来轨迹偏移，共 `N*3+3+S*3`；加权均方差搜索 + 同剪辑时间连续性偏置）。
  - **测试与基准**：`tests/Orion.AnimationCore.Tests`（226 项，`dotnet run --project tests/Orion.AnimationCore.Tests -c Release`）：采样精度、量化压缩率与静态裁剪边界、真实 `Idle.anim` 对拍（旋转最大偏差 0.14°、平移 8.5e-5，7452B → 2560B / 34%）、局部↔模型往返、混合/叠加/分层、双骨/瞄准/注视/多骨 IK、引擎适配与 `AnimatorRuntime` 接入、74 关节三通道最坏情况基准（Release：采样 ~12µs/次、混合 ~1.2µs/次、Local→Model+矩阵 ~2.5µs/次、1000 次采样+混合 0 B 托管分配；压缩后 358160B → 149850B / 42%）；并覆盖状态机/多层/Additive/同步、IK 组件与贴地/弹簧骨/布娃娃、重定向、Motion Matching、Morph 导入与轨道、物理射线（Release 与 Debug 均 PASS，`--ui-test` 250 项 PASS）。
- 引擎运行时：`PoseBuffer` 采样/按权重混合并回写（旧曲线剪辑）；`AnimatorRuntime`（播放/循环/速度/采样）对骨骼剪辑使用 `SkeletalClipPlayer`——首次评估时把 `Skeleton` 层级映射为核心 `Skeleton`（骨骼绑定姿势优先取 `ModelAsset.Bones`，否则取当前 Transform）、把 `AnimationClipData.SkeletonTracks` 经 `SkeletalClipCompiler` 编译为压缩 `Animation`（按剪辑实例/根缓存，切换或重载剪辑自动重建），每帧 `SamplingJob` → 只回写剪辑实际驱动的通道到对应骨骼 Transform；无可用骨架时回退旧 `SkeletalPose.Apply`（保留 `SkeletalPose.CountResolved` 与曲线路径兼容）。`AnimationSystem` 驱动场景内全部 `Animator`；`BlendTree1D` 提供阈值权重混合；`SkeletalClipPlayer` 还暴露 `ModelSpacePose` + `UpdateModelPose()` / `WritePoseToTransforms()`，可对 `Pose` 运行 `LocalToModelJob` → IK 作业 → `ModelToLocalJob` 再把结果写回骨骼。`IKConstraintSolver.Apply` 是统一的评估后处理（携带 `dt`）：本地→模型空间后按组件顺序执行双骨/LookAt/多骨 FABRIK IK、`FootGrounderConstraint` 自动贴地（含骨盆下沉、脚掌法线对齐、任意 `WorldUp`）、`SpringBoneConstraint` 弹簧骨与 `RagdollConstraint` 程序化布娃娃，再回写局部姿态并标记写入通道；`AnimatorRuntime` 的单剪辑/控制器路径（`PostProcessPose`，在根运动之后）与编辑器 Animator 预览都接入该后处理。
- **GPU 线性混合蒙皮**：`SkinnedMeshRenderer`（`ModelGuid` + 可选每子网格材质覆盖 `MaterialGuids` + Cast/Receive Shadows + Tint）渲染导入模型；模型根下 `Skeleton` 子物体承载绑定姿势骨骼层级（`ModelInstance.Instantiate` 按 `ModelAsset.Bones` 顺序创建，74 个节点）。`SceneRenderer` 每帧对每个蒙皮实例计算 `palette[bindIndex] = (invRendererWorld · boneWorld) · InverseBind`（每骨骼 64B），写入每视图 8MB 的 `SkinPalette` storage buffer；`ObjectUniforms.P0 = (skinBase, skinnedFlag)`、`P1 = (morphBase, morphTargets, morphVerts, 0)`、`P2/P3 = 8 个 morph 权重`，并新增每视图 4MB 的 `MorphBuf`（见 Morph 条目）。顶点着色器（`Standard.wgsl` / `GraphPBR.wgsl` 通过 group3 binding9 读取调色板；`Shadow.wgsl` / `DepthOnly.wgsl` / `SelectionMask.wgsl` 通过 group2 binding0）按 4 关节权重混合矩阵并变换位置/法线/切线（Morph 在蒙皮前叠加）；阴影、深度、选中轮廓全部支持蒙皮。每个蒙皮实例按子网格绘制（Robot 3 个 draw call，共享同一调色板基址）；所有网格统一使用 80 字节顶点布局（静态网格 `p0.y = 0` 不走蒙皮分支）。
- **Animator Controller（v0.14，`.controller` JSON 资产，`AssetKind.Controller`）**：
  - **数据模型**（`Orion.Core/Assets/AnimatorControllerData.cs`）：`parameters`（Float / Int / Bool / Trigger，含默认值）、`states`（`motion`: 单 Clip 或 1D 阈值混合树 / 2D 反距离权重混合树，`speed` / `loop` / 编辑器节点 `x,y`）、`transitions`（`from` 为状态名或 `*` 表示 Any State、`to`、AND 条件列表 `If/IfNot/Greater/Less/Equals/NotEqual + threshold`、`hasExitTime/exitTime`(归一化 0..1)、`duration`(秒，0 为瞬切)、`canTransitionToSelf`）、`defaultState`；`AnimationClipData` 新增 `events`（`time` 秒 + `name`）事件帧，`AssetDatabase` 提供 `CreateController / LoadController / SaveController` 与 `ctrl:` 缓存失效。
  - **运行时**（`AnimatorControllerRuntime`，建立在 `SkeletalRig` + 核心库作业上）：参数读写/触发器自动消费（仅在转换实际触发时清除 Trigger）；状态时间以 0..1 归一化相位推进（`dt * Speed * state.Speed / state.Duration`，循环取模/非循环钳位，混合树各子剪辑按归一化相位同步）；每帧按顺序检查当前状态的出边转换，再检查 Any State（默认跳过目标为当前状态的 Any State，除非 `canTransitionToSelf`）；条件全部满足且 Exit Time 到达即触发；转换用双状态交叉淡化（source 继续推进，`α = elapsed/duration` 精确混合两姿态，淡出完成后释放）；手动 `CrossFade(name, duration)` / `Play(name)`；单剪辑状态的事件帧按 `(prevNorm, nextNorm]` 触发（循环回绕时覆盖尾段与头部，带浮点边界容差）；根运动由 `RootMotion.Apply` 提取骨架根关节（joint 0）局部增量并应用到 Animator GameObject 的 Transform（位置按根旋转/缩放变换、旋转相乘），同时把根关节固定在绑定姿势避免蒙皮重复位移；切换状态后上一状态独有的通道会在一帧内复位回绑定姿势。单个运行时全部姿态/标志缓冲预分配，`Update + Evaluate` 零托管分配（除事件回调）。
  - **引擎接入**：`Animator` 组件新增 `ControllerGuid`、`ApplyRootMotion`（保留 `ClipGuid` 作为无 Controller 时的单剪辑/旧曲线回退）；`AnimatorRuntime` 优先走 Controller，暴露代理方法 `SetFloat/SetInt/SetBool/SetTrigger/ResetTrigger/GetFloat/GetInt/GetBool/CrossFade` 与 `AnimationEvent` / `StateChanged` 事件；单剪辑路径同样支持事件帧与根运动。`AnimationSystem` 在 Play 模式驱动控制器，进入/恢复 Play 时重置到默认状态；旧曲线剪辑与 `PoseBuffer`/`BlendTree1D` 保持兼容。
  - **二进制缓存**：`Orion.AnimationCore.AnimationBinary`（`ORAC` magic + 版本 + 源文件 stamp + 骨架 stamp + 压缩数组，校验失败安全返回 false）；`SkeletalRig.GetOrCompile` 对带 GUID 的剪辑经 `SkeletalClipCache.LoadOrCompile` 读写 `Library/Artifacts/AnimCache/<clipGuid>_<skeletonStamp>.animc`，源文件 mtime+size 或骨架关节布局变化即失效重编，损坏缓存自动回退重编并修复，命中时跳过离线压缩（`SkeletalClipPlayer.CompiledFromDiskCache` 可观测）。
  - **Animator 编辑器面板**（Dock 面板 id `animator`，标题 `Animator`，默认与 Animation 同栈打开、不自动最大化）：工具栏提供 Controller 资产下拉 / New / 预览播放 / 目标模型（可 `Use Sel.` 切换）；左列滚动区为参数列表（名称/TF、类型/默认值、增删）与状态列表（选中高亮、默认状态 `D` 标记、增删）；中间状态图绘制 Any State 节点、可拖拽状态节点、过渡箭头（自环弧、选中高亮、当前预览状态绿色描边）；下方详情区在选中状态时编辑名称、Motion 类型、Clip、混合树参数与混合剪辑（阈值或 X/Y 坐标）、Speed/Loop/Set Default 以及该状态与 Any State 的过渡列表（添加/选择/删除）；选中过渡时编辑目标状态、Fade 时长、Exit Time 开关与值、Can Transition To Self、条件列表（参数/比较模式/阈值/增删）与删除；所有编辑立即写入 `.controller` 并重建预览运行时。编辑模式预览直接驱动目标模型的 `SkeletalRig`（播放按钮推进控制器并评估）；控制器编辑支持 Ctrl+Z/Y 撤销/重做（见下）。
  - **多层与 Avatar Mask（v0.15/v0.16）**：`AnimatorControllerData.Layers`（`ControllerLayer`: `name` / `weight` / `mask`(子树根关节路径列表，空=全身) / `mode`（`Override` 覆盖或 `Additive` 相对绑定姿势差值叠加）/ `syncPhase`（层当前状态的归一化相位跟随基础层，用于分层移动或上身覆盖）/ 独立 `states`/`transitions`/`defaultState`，参数与基础层共享）；运行时为每层编译独立状态机（与基础层并行推进、独立事件与过渡；Additive 层的旋转为 `inv(restLocal)*poseLocal`、平移为相对 rest 偏移、缩放为相对 rest 比例，按 `weight × mask` 叠加；SyncPhase 层不再独立推进时间而直接镜像基础层相位并照常触发事件），评估时先算各层内部 crossfade 姿态，再逐通道混合到基础层组合姿态（仅该层实际动画的通道），最后统一按根运动→`PostProcessPose`(IK/贴地)→写入并复位上一帧旧通道；支持 `CrossFadeLayer(layer, state, duration)` 与层状态查询。Animator 面板左列新增层下拉（Base/各层/`+ Add Layer`），选中层后详情区顶部可编辑层名称、Mode、权重、Sync Phase、遮罩路径并 `Remove Layer`，状态图/状态/过渡/混合树编辑全部作用于当前层（预览高亮按层显示）。
  - **混合树事件帧（v0.16）**：BlendTree1D/2D 状态在推进时按“主导子剪辑”（1D 取权重 ≥ 0.5 的一侧，2D 取参数最近的子剪辑）触发其 `events` 事件帧，单剪辑状态行为不变。
  - **IK 约束组件（v0.15）**：`Orion.Core` 新增 `TwoBoneIKConstraint`（Root/Mid/Tip 关节路径、目标 Transform 路径或模型空间 TargetPosition + Offset、Pole 路径/模型点、UsePole、Weight）与 `LookAtIKConstraint`（Joint、目标路径/模型点、ForwardAxis/UpAxis、可选 Pole 滚转、Weight、MaxAngleDegrees）；`IKConstraintSolver` 在 Animator 评估后把约束施加到混合后的局部姿态（LocalToModel → 双骨/瞄准 IK → ModelToLocal，回写旋转并标记写入通道）；`AnimatorRuntime` 的单剪辑路径与 Controller 路径（经 `AnimatorControllerRuntime.PostProcessPose`）以及 Animator 编辑器预览都会执行这些约束；Inspector 支持编辑全部字段，Add Component 菜单新增 `Two Bone IK` / `Look At IK`，SceneSerializer 完整读写。
  - **自动贴地（v0.16）**：`Orion.Core` 新增 `SceneRaycast`（对启用中的场景 Collider 做几何射线检测：`BoxCollider` 支持旋转 OBB、`SphereCollider`、`CapsuleCollider` 按包围盒近似，支持 `layerMask` 与 `ignore` 子树；不依赖 BEPU、编辑模式即可用）；`FootGrounderConstraint` 组件（`LeftFootJoint` / `RightFootJoint` 脚部关节路径、`FootOffset` 离地间隙、`SnapDistance` 最大垂直吸附距离、`RayUp`/`RayLength` 射线参数、`Weight`、`LayerMask`）：`IKConstraintSolver` 对每只脚从动画脚位上方发射向下射线，命中且脚离地不超过 `SnapDistance`（或脚陷入地面）时把脚驱动到落点（修正量按 `Weight` 与 `SnapDistance` 夹取，脚高过地面超过 `SnapDistance` 的摆动期不处理），按 `parent(parent(foot)) → parent(foot) → foot` 双骨 IK 求解并保留当前膝盖弯曲方向，双脚本体同时处理；Inspector 与 Add Component（`Foot Grounder`）已接入，SceneSerializer 完整读写。v0.17 起支持 `HipJoint`/`MaxPelvisDrop` 骨盆下沉、`FootRotationWeight`/`FootUpAxis` 脚掌法线对齐与任意 `WorldUp`（见下）；射线仍为轻量几何射线，不依赖 BEPU。
  - **多骨 IK（FABRIK，v0.17）**：核心库 `FabrikJob` + 组件 `MultiBoneIKConstraint`（`RootJoint` / `TipJoint` 关节路径、`TargetPath` 世界 Transform 或模型空间 `TargetPosition` + `TargetOffset`、`Iterations`、`Tolerance`、`Weight`）；`IKConstraintSolver` 解析目标后沿父链构建骨链迭代求解并保持骨长，尾部旋转向子树传播；Inspector 与 Add Component（`Multi Bone IK`）、SceneSerializer 已接入。
  - **自动贴地打磨（v0.17）**：`FootGrounderConstraint` 新增 `HipJoint`（骨盆关节路径）、`MaxPelvisDrop`（最大下沉量 0.25）、`FootRotationWeight` / `FootUpAxis`（脚掌局部上轴按落点法线旋转对齐，按权重 Slerp）与 `WorldUp`（射线与修正方向，默认 +Y）；`IKConstraintSolver` 在双脚吸附后若腿长不足以够到落点，沿 `WorldUp` 反向下沉 `HipJoint` 子树（仅平移、夹取 `MaxPelvisDrop`，标记平移写入通道），再按命中法线对齐脚掌并传播到脚趾。
  - **程序化二级运动（SpringBones，v0.17）**：`SpringBoneConstraint`（`TipJoint`、`BoneCount`、`Stiffness`、`Damping`、`Gravity`、`GravityDirection`、`Weight`）——`IKConstraintSolver` 从 `TipJoint` 沿父链取 `BoneCount` 个关节作世界空间 Verlet 弹簧链（重力 = 9.81 × `Gravity` 沿方向、阻尼、拉向动画位置的刚度、两轮骨长约束），将模拟段旋转差按 `Weight` Slerp 回姿态；`dt` 由 Animator 更新传入。
  - **程序化布娃娃（Ragdoll，v0.17）**：`RagdollConstraint`（`RootJoint`、`Blend`（0=动画、1=完全布娃娃）、`Gravity`、`Damping`、`Iterations`、`CollideGround`、`CollisionRadius`、`RayUp`/`RayLength`、`LayerMask`）——对根子树全部关节做世界空间 Verlet 粒子模拟，父骨长度约束迭代，`SceneRaycast` 碰撞体约束（含地面钳制），按主孩子位置重建旋转并按 `Blend` 与原姿态混合、同步根平移（标记 `FlagTranslation`）；模拟状态保存在组件实例上，不从场景序列化状态字段。
  - **骨骼重定向（v0.17）**：`Orion.Animation.SkeletalRetargeter.RetargetClip(sourceClip, sourceRig, targetRig, translationScale?, sampleRate?, boneOverrides?, clipName?)` 逐帧采样源剪辑 → `PoseRetargeter`（rest-pose 相对模型空间旋转 delta 传递 + 平移 delta 高度比缩放）→ 为目标全部已映射关节导出目标骨骼路径的 Rotation 轨（平移有变化时额外导出 Translation 轨），并复制事件帧。
  - **Motion Matching（v0.17）**：`Orion.Animation.MotionMatchingPlayer.Build(rig, clips, config)` 用 `SkeletalRig` 编译各剪辑并构建 `MotionMatchingDatabase`（30Hz 特征库）；`SetState(clipIndex, time)`、`Update(dt, advance, desiredVelocityLocal)` 推进并按当前姿态 + 期望局部速度 `BuildQuery` → `Search`（加权均方差 + 同剪辑时间连续性偏置），当最佳帧来自不同剪辑或时间跳变超过 `SwitchThreshold` 时按 `BlendDuration` 启动交叉淡化；`Evaluate()` 混合两状态经 `PostProcessPose` 后写回并复位旧通道。
  - **Morph / Blendshape 全链路（v0.17）**：`MeshData.MorphTargets`（`MorphTarget{Name, PositionDeltas, NormalDeltas}`，`.mesh` 产物 v3）；`GltfImporter` 读取 `targets` 的 POSITION/NORMAL delta 与 `extras.targetNames` 并全局合并，`weights` 动画通道生成 `AnimationClipData.MorphTracks`；`AssetDatabase` ImporterVersion 6 触发重导入，`.model` 产物 v2 保存 morph 目标；`SkinnedMeshRenderer.MorphWeights` + `MorphTrackApplier.Apply(owner, clip, timeSeconds)` 在运行时按轨写入（长度不足自动重建）；GPU 侧 `SceneRenderer` 每帧按模型 GUID 上传 morph delta 到每视图 `MorphBuf`（262144 vec4 / 4MB，每目标 `vc×2` vec4：位移 + 法线），`ObjectUniforms.P1/P2/P3` 携带 morph 基址/目标数/顶点数与 8 个权重，`Standard.wgsl`/`GraphPBR.wgsl`（group3 binding10）与 `Shadow`/`DepthOnly`/`SelectionMask`（group2 binding1）在顶点着色器蒙皮前叠加位移/法线；SkinnedMeshRenderer Inspector 为前 8 个目标显示 `Morph <名称>` 滑块。
  - **事件帧编辑与 Undo（v0.15）**：AnimationClip 资产 Inspector 新增 `Events` 区域（时间/名称行、删除、`+ Add Event`），修改立即写回 `.anim` 并接入 `UndoKind.Animation` 与动画预览刷新；控制器资产的所有编辑（参数、状态、过渡、混合树、层、节点拖拽）通过 `_controllerBaselineJson` 前后对比进入 Undo 栈（`UndoKind.Controller`，0.8s 合并窗口），Ctrl+Z / Ctrl+Y 可撤销/重做并自动重载面板与预览。
  - **性能调度（v0.15）**：`AnimationSystem.ParallelUpdate`（开启后先顺序准备各运行时，再用 `Parallel.For` 并行执行多角色的 `Update+Evaluate`）；`AnimationSystem.AnimationLod` + `LodViewPosition` / `LodNearDistance` / `LodFarDistance`（范围内每帧更新、超过近距每 2 帧、超过远距每 4 帧，跳帧保留上一姿态）。
  - **示例资产**：`Assets/Controllers/RobotLocomotion.controller`（Speed Float、Jump/Punch Trigger；`Locomotion` 1D 混合树 Idle/Walking/Running + `Jump`/`Punch` 单剪辑状态；Any State→Jump、Locomotion→Punch 以及 Exit Time 返回过渡），用于 `--demo-ui 19/20/21` 截图与手动体验；Project 面板双击 `.controller` 会打开 Animator 面板与资产 Inspector（摘要 + `Open Animator` 按钮）。
- 动画编辑器：见上文交互说明；修改关键帧会标记脏数据并在切换 Clip/退出时写回 `.anim`，场景视图实时预览。**骨骼剪辑**在动画面板显示专用只读视图：左侧列出全部骨骼轨（`骨骼 · rotation/position/scale` + 父路径），Dope Sheet 显示每轨关键帧菱形（按类型着色），曲线区显示选中轨的通道曲线（位移/缩放 x/y/z；旋转四元数 x/y/z/w），时间轴可拖动擦洗并实时驱动场景中的机器人（切换剪辑时先把骨架重置到绑定姿势）。

## UI 库（`Orion.UI`）

- **单一 SDF 着色器**（`UI.wgsl`）：圆角矩形填充/描边、软阴影、字形蒙版、纹理贴图、圆角贴图蒙版、纯色三角形、抗锯齿线段，全部在片元用像素空间 SDF 做 1px 抗锯齿；顶点色按 sRGB 存 8bit 在着色器内线性化，混合在线性空间进行，输出到 sRGB 交换链。
- **批处理**：`UIDrawList` 自动按（纹理 ID，裁剪矩形）分批；`UIRenderer` 每批设置 Scissor + 绑定组 + `DrawIndexed`；动态顶点/索引缓冲自动扩容；字体图集脏时整图上传。
- **字体**：`FontAtlas` 用 StbTrueTypeSharp 按需栅格化到 1024² R8 图集（货架打包、按 (字符, 字号) 缓存度量）。
- **控件**：Button（多种样式）、Toggle、FloatField（拖拽+文本编辑）、Vec3Field、ColorField（色板弹窗 + Alpha 滑条）、TextField、Dropdown、ScrollView、Popup（延迟到帧末绘制在最上层并拦截点击）、Clip 栈、游标式堆叠布局 `Gui.Cursor`；ID 化的热区/激活/焦点/拖拽状态。

---

## 编辑器（`Orion.Editor`）

- 单 swapchain 帧循环：收集输入 → 推进 Play/动画预览 → 布局计算 → Scene/Game 视图离屏渲染（RenderGraph）→ 输出纹理注册到 UI 纹理表 → 立即模式 UI 绘制全部面板 → UI Pass 渲染到交换链 → Present。
- **面板**：MenuBar（File/Edit/Assets/GameObject/Component/Window/Help 带下拉菜单，大部分菜单项有实际功能；Edit 菜单含 Undo/Redo/Copy/Paste/Duplicate/Delete）、Toolbar（工具切换、Center/Pivot、Local/Global、播放/暂停/单步）、Hierarchy（见下文专节）、Scene/Game 视图（子工具栏开关 Grid/Shadows/SSAO/Bloom、坐标轴 Gizmo、所有选中对象的轮廓描边、HUD 统计）、Inspector（单对象检查器、多对象共享编辑、Material/Texture/Mesh/Animation/Scene/AnimatorController 资产检查器）、Project、Console（Clear/Collapse、计数徽标、详情条）、Animation、Animator（Controller 状态图/参数/过渡/混合树编辑 + 预览）、StatusBar（GPU/后端/场景/FPS/存活纹理数/模式）。
- **主题**：Unity 风格深色工具主题（扁平、紧凑 12px 字体、2px 圆角、1px 深色描边、蓝色选中高亮、标签页顶部色条），全部图标为代码矢量绘制（`Icons.cs`），无位图依赖。
- 窗口 `1600×900`，布局随窗口自适应；`--capture` 使用 GDI 截取客户区并 PNG 编码，便于回归验证。

---

## 已知限制与后续路线

- 渲染：暂无 TAA/运动矢量、光照探针/反射探针（环境光来自单一 HDRI 的 SH9 + 近似镜面，无屏幕空间/盒投影反射）、屏幕空间反射、GPU 遮挡剔除、MSAA（当前 FXAA）、体积雾/光柱、面光源、PCSS/接触阴影（点光阴影为 3×2 距离图集 9-tap PCF，最多 2 盏点光 + 4 盏聚光 + 4 级联方向光；无点光环阴影/阴影贴图缓存复用）；HDRI 仅支持 Radiance `.hdr` 等距柱状图（无 `.exr`、无 GGX 预卷积 cubemap，镜面用 CPU 盒式 Mip 近似、漫反射用 SH9）；色调映射支持 ACES（默认）/ Khronos Neutral / Reinhard 三套可选算子（`RenderSettings.TonemapMode`），高度雾与均匀雾可叠加；Shader Graph 支持 Fragment / Vertex / Light 三个阶段（Godot light() 风格逐光源自定义光照，空的 Light 阶段等价于内置 PBR）与 Godot 风格 `render_mode`（`unshaded` / `ambient_light_disabled` / `shadows_disabled` / `fog_disabled` / `cull_back|front|disabled` / `depth_draw_opaque|always|never` / `depth_test_disabled` / `blend_mix|add|sub|mul`），图材质使用自有的 Shadow / DepthOnly / SelectionMask 管线（跟随顶点位移与 Cutout 镂空），仍缺：`shader_type: post/sky` 图、Subgraph 函数节点、关键字变体（compile-time variant）、自定义几何 Pass / 模板测试、Light 阶段的动态分支采样（当前 Light 阶段 `Sample Texture` 使用主 UV 在 fs_main 顶层的梯度做 `textureSampleGrad`，剪切 UV 的 mip 级别为近似）、每图最多 16 个数值属性 + 3 张贴图，材质缩略图仍用 Standard 近似渲染；渲染图暂不做自动 Pass 重排（仅裁剪 + 池化/别名）。
- 物理：未做触发体回调与关节约束（布娃娃为程序化 Verlet，不驱动 BEPU 刚体）；未启用 BEPU 多线程调度器；`MeshCollider` 仅凸包；`PhysicsWorld.Raycast` 返回最近单命中，不支持形状扫描/重叠查询与触发体。
- 动画：`Orion.AnimationCore` + `AnimatorControllerRuntime` 已具备单层基础 + 多层（Override/Additive、权重、Avatar Mask 子树/精确路径、Sync Phase、独立状态机/事件）、1D/2D 混合树（含主导子剪辑事件）、过渡/AnyState/触发器/Exit Time、事件帧（运行时 + Animation 资产 Inspector 编辑 + Undo）、根运动、双骨/瞄准/注视/多骨 FABRIK IK 作业与组件化约束、SceneRaycast + FootGrounderConstraint 自动贴地（含骨盆下沉、脚掌法线对齐、任意 `WorldUp`）、程序化弹簧骨与布娃娃、骨骼重定向（`PoseRetargeter`/`SkeletalRetargeter`）、Motion Matching（数据库/播放器）、Morph/Blendshape（glTF 导入→轨道→GPU 顶点混合）、`.animc` 磁盘缓存、控制器 Undo/Redo、多角色并行更新与按距离降频的动画 LOD；仍缺：多活动过渡队列/中断策略、状态内 Clip 级镜像与根运动曲线烘焙、旧曲线剪辑的根运动（根运动仅对骨骼路径生效，事件帧对单剪辑路径均生效）、人形 Avatar 语义映射与 T-Pose 编辑器（重定向目前按骨骼名/路径或显式 override）、Motion Matching 大型数据库加速结构（当前逐帧线性遍历 + 同剪辑连续性偏置）、布娃娃与 BEPU 刚体双向耦合及关节碰撞形状（当前世界空间 Verlet + `SceneRaycast` 约束）、弹簧骨碰撞与多分支链（当前单链无碰撞）、Morph 运行时曲线编辑 UI 与超过 8 个目标同时生效、SIMD SoA 混合更新；2D 混合树使用反距离权重（非 Unity 精确 Freeform/Directional 算法）；自动贴地射线仍为轻量几何射线（`CapsuleCollider` 按包围盒近似，未接入 BEPU）；离线压缩在首次运行时编译并缓存到 `Library/Artifacts/AnimCache`（缓存校验依赖源文件 mtime+size 与骨架布局，未内置压缩算法版本迁移）；`ParallelUpdate` 需开启且要求各角色独立（共享同一 Animator/骨骼树或同帧修改同一 Transform 的场景不适用）。
- 资产：支持 PNG、OBJ 与 glTF 2.0（.glb/.gltf，骨骼蒙皮 + 动画 + morph targets + **全 PBR 贴图导入**：baseColor / normal / metallicRoughness / occlusion / emissive 的内嵌 PNG bufferView、`data:` URI 与外链 PNG，金属粗糙度与遮蔽按 R=AO/G=Roughness×roughnessFactor/B=Metallic×metallicFactor 打包为 `<Material>_ORM.png` 线性贴图，支持采样器 wrap/filter、`KHR_materials_emissive_strength`，`KHR_texture_transform` 仅 baseColor 的 scale/offset 生效）；仍不支持 JPEG 贴图（仅告警跳过）、非三角图元、KHR 压缩扩展（Draco/meshopt）、`KHR_materials_unlit`（仅告警）、`KHR_texture_transform.rotation`、TEXCOORD_1 及以上；morph 仅导入 POSITION/NORMAL delta 与权重轨（不支持 texture coordinate delta，GPU 同时最多 8 个目标生效）；无 FBX、Prefab、音频/字体资产；纹理导入已支持按图形后端自动 BC 压缩（BC1/BC3/BC4/BC5，不满足块对齐或后端不支持时回退 RGBA8）与 Mip 链生成，但尚无 ETC2/ASTC 等移动端格式与 BC7 编码器；材质支持内置 Standard（Metallic/Roughness 工作流 + ORM 打包贴图 + Emissive 贴图）与任意 Shader Graph 资产；蒙皮调色板上限 128 关节/实例，WebGPU 仅保证 4 个 bind group（蒙皮 buffer 复用 PBR 的 group3 与深度管线的 group2）。
- 编辑器：Dock 系统已有标签右键菜单（Float/Dock、Maximize/Restore、Close）、拖出浮动与"上次位置"记忆，但暂无标签拖拽排序预览线 / 布局下拉预设（Default 外），首次打开的 Shader Graph 面板默认与 Animation 同处右下角较小区域（拖大一次后会被记住）；无 Prefab / 多场景同时打开；Gizmo 暂无平面双轴手柄与吸附（Snap）；组件 Gizmo 已覆盖 Camera / Light / Collider（图标、范围线框与主要参数手柄），暂无音源/AudioSource、Rigidbody 质心、IK 目标手柄与碰撞体顶点/边手柄；地形/画笔等高级工具未实现；层级面板已有多选、复制粘贴、拖拽改父级/排序、搜索过滤与键盘导航，但暂无 Unity 的 Scene Visibility（眼睛图标临时隐藏）、锁定图标与 Copy Path 到系统剪贴板；SkinnedMeshRenderer 仅暴露前 8 个 morph 目标滑块，无独立 blendshape/clip morph 曲线编辑器。
- 平台：Windows x64 验证通过（Vulkan 后端）；wgpu-native 轮询使用 `DllImport` 直接绑定，Linux/macOS 需按平台名调整库名。

已在 v0.2 完成：变换 Gizmo 拖拽、Undo/Redo（场景/材质/动画）、资产拖放、布局持久化、聚光灯实时阴影、内置回归自测。

v0.21 R3 光影质量：HDRI 环境光照（`.hdr` + 天空 + SH9 漫反射 + 粗糙度镜面）、点光源立方阴影（3×2 距离图集 + 图材质 `fs_point`）、解析高度雾与三套色调映射算子（`--selftest` 48 项、`--render-test` 4 场景、`--ui-test` 275 项，8 套回归全部 PASS，0 条 WebGPU 校验错误）：
- **HDRI 环境与 IBL（R3-A）**：`AssetDatabase` 将 `.hdr` 注册为 Texture 资产（不参与 PNG 导入/压缩）；新增 `Orion.Rendering/HdrEnvironment.cs`（`HdrImage.Load` 解析 Radiance RGBE：新式逐通道 RLE + 旧式平铺扫描线、线性浮点转换；`EnvironmentMapData.Build` 生成 512×256→16×8 共 6 级 CPU 盒式滤波 RGBA16F Mip 链并预计算 SH9 辐照度系数，已折叠余弦瓣权重 l0=1/l1=2/3/l2=1/4）；`SceneRenderer.GetEnvironment` 缓存 GPU 贴图（`Rgba16float` + 完整 Mip 链，`GpuTexture.UploadRaw` 原始字节上传），`InvalidateAsset`/`Dispose` 释放；`FrameUniforms` 新增 `EnvParams`（强度/旋转弧度/是否启用/最大 Mip）、`Sh0..Sh8`（9×vec4）与 `FogParams`（高度雾密度/基准高度/衰减），`FrameUbo` 扩至 1280 字节；`LFrame` 新增 binding 4（环境贴图）/5（采样器），新布局 `LFrameSky`（0 UBO / 1 贴图 / 2 采样器）供 `PL_Skybox`；`FrameBgPbr`/`FrameBgSky` 在环境贴图变化时重建。新增 `Ibl.wgsl`（`envEquirectUV` 旋转等距柱状映射、`envSampleLod`、`envDiffuse` SH9 旋转求值、`envSpecular` 按 roughness² 选 Mip），`Skybox.wgsl` 有环境时直接采样 HDRI，`Standard.wgsl`/`GraphPBR.wgsl` 新增 `if (frame.envParams.z > 0.5)` 分支：漫反射 `envDiffuse(N) * diffColor * ao`，镜面 `envSpecular(R, roughness) * fresnel * ao * (0.65+0.35(1-roughness)) * 1.35`；无环境时保留原程序天空公式（旧场景仅因分支重排产生 ≤1 LSB 差异，Golden 已重写）。`Tools/gen_hdr_env.py` 生成 `Assets/Textures/Studio.hdr`（512×256 RLE，三块柔光箱 + 天顶柔光 + 暖灰地面反弹，固定 GUID）。
- **点光源立方阴影（R3-B）**：每盏投影点光源（最多 2 盏，`RenderSettings.PointShadows` 默认开、`PointShadowResolution` 默认 512）用 3×2 图集（即 3 列 × 2 行立方体面 +X/-X/+Y/-Y/+Z/-Z，图集宽 3×res 高 2×res）存储线性距离 `distance/range`（`Rgba16float`）；`ShadowUniforms` 增加 `pad0`（光位置 xyz + range）并在 C# `FrameData.ShadowUniforms.Pad0` 复用；新增 `PointShadow.wgsl`（顶点含 morph/GPU 蒙皮，输出 `dist` 到片段；`PL_Shadow` 布局）与 `GraphShadow.wgsl` 新增 `fs_point`（同样做 Cutout 裁剪，`dist` 通过 VSOut `@location(3)` 传递，避免片段读 Vertex-only UBO）；`SceneRenderer.Graph.cs` 新增 `GetPointShadowPipeline(gs, cull)`；渲染器在聚光阴影后新增 `PointShadow{p}` 通道：单次 RenderPass 内用 `RenderPassEncoderSetViewport`/`SetScissorRect` 逐面绘制 6 个 90° 面（共享 `PointShadowDepth` 瞬时深度纹理，图集 Clear 为 1），`PointShadowUbo`（12×256 动态槽）写入每面 `perspective(90°) * LookAt(faceDir, faceUp)`；`LightData.spotParams.w` 对点光存图集槽位；`Shadows.wgsl` 提供 `evalPointShadow`（6 面方向→面内 UV→图集 UV、边界夹取、9-tap PCF 比较距离−0.012 + 法线偏移 0.03），在 `Standard.wgsl` 点光分支 / `GraphPBR.wgsl` 点光分支按 `mix(1, ps, shadowStrength)` 乘入衰减（图内 `GRAPH_SHADOWS_DISABLED` 时跳过）；`LShadowTex` 新增 binding 11/12（点光图集 0/1）+ 13（线性夹取采样器），`extraBg` 绑定图集或 1×1 白色占位；`RenderResult.PointShadowLights` 与 `Renderer.LastPointShadowLights` 供测试；无投影点光的旧场景（`RtAddPoint` 默认 CastShadows=false）零变化。
- **高度雾与色调映射（R3-C）**：`RenderSettings` 新增 `HeightFogDensity/HeightFogBaseHeight/HeightFogFalloff`、`EnvironmentGuid/EnvironmentIntensity/EnvironmentRotation`、`TonemapMode`（0=ACES、1=Khronos PBR Neutral、2=Reinhard）、`PointShadows/PointShadowResolution`；`Standard.wgsl`/`GraphPBR.wgsl` 雾改为均匀雾 + 解析高度雾（沿视线对 `density·exp(-falloff·(y-base))` 积分，`k=falloff·dy` 小量用 Taylor 近似），`hFog=0` 时与原指数雾数值等价；`Tonemap.wgsl` 新增 `neutralFilm`（Khronos PBR Neutral）与 `reinhardFilm`，算子经 ParamsUbo p1.z 选择（默认 0 保持原 ACES 输出）；编辑器 `EditorApp` 增加 `SceneEnvironmentGuid/Intensity/Rotation/SceneHeightFogDensity/SceneHeightFogFalloff/SceneTonemapMode` 覆盖字段（默认程序天空，demo 30 启用）。
- **示例与测试**：新增 `Assets/Materials/Studio Plaster.mat`（哑光浅灰地面，GUID 固定）与 `Assets/Textures/Studio.hdr`；`Scene.Lighting`（`SceneLighting`：环境贴图 GUID/强度/旋转/高度雾/色调映射）成为场景级配置并随 `.scene` 序列化（`"lighting"` 字段，仅非默认时写出），编辑器 Scene/Game 视图直接读取 `Scene.Lighting`；`EditorApp.EnsureShowcaseScenes()` 首次启动时把渲染展示场景固化为真实 `.scene` 资产并提交到工程：`Assets/Scenes/PBR Showcase.scene`、`Graph Showcase.scene`、`Lighting Studio.scene`（含 `lighting` 配置），可在 Project 面板双击/Scene 资产 Inspector 的 Open Scene 打开；新增 `--scene <relPath>` 启动参数直接打开指定场景；`EditorApp.RenderTest.cs` 新增 `BuildLightingStudio`（HDRI 环境 + 暖色投影点光 + 冷色补光 + 方向光 + 哑光地板 + 金属球/木块/图材质镂空环）与 `ApplyLightingStudioSettings`，`--render-test` 场景元组新增 `configure` 回调与 `lighting_studio` 场景（验证 `LastPointShadowLights == 1`、0 校验错误，Golden `Screenshots/render/lighting_studio.png`；其余 3 个 Golden 因 WGSL 分支重排出现 ≤1 LSB 差异已重写）；`--selftest` 新增 5 项（.hdr 资产注册、RGBE 解码尺寸、CPU Mip 链字节尺寸、SH9/Lmax、GUID 稳定），共 48 项；`--demo-ui 30` 演示场景截图 `Screenshots/lighting_studio.png`；其余 7 套回归全部 PASS。
- **踩坑记录**：WGSL 保留字 `ref`（改 `distRef`）；`LShadowFrameDyn` 仅 Vertex 可见，片元读 `shadow.pad0` 会导致管线创建失败（改为 VSOut varying 传 dist）；点光阴影分支不能用 `shEnabled`（其含义是级联阴影是否启用）作门控，否则无投影方向光时点阴影失效；Radiance `.hdr` 分辨率行在空行之后需单独解析。
- **限制（R3）**：`Studio.hdr` 为程序化生成；点光阴影每盏 6 面重复绘制、无缓存复用，最多 2 盏；高度雾仅解析近似、无体积雾；镜面 IBL 用盒式 Mip 近似而非 GGX 预滤波 cubemap；无反射探针/SSR。

v0.20 R2 Shader Graph 多阶段：Godot `light()` 风格 Light 阶段 + `render_mode` + 几何 Pass 图管线（`--selftest` 43 项、`--ui-test` 275 项、`--render-test` 3 场景，8 套回归全部 PASS，0 条 WebGPU 校验错误）：
- **Light 阶段（每光源自定义光照）**：`ShaderGraphData.LightMasterType = "light_master"` / `LightMaster` / `EnsureLightMaster` / `HasCustomLight`（Light Output 有连线才启用），`CurrentVersion = 3`，旧图/模板自动带空的 Light Output（空 Light 阶段 = 内置 PBR，GraphPBR.wgsl 中内置循环逐字保留，R1 两个 Golden 场景零像素差异）。Light 阶段节点（仅 Light 阶段可用）：`light_color` / `light_attenuation` / `light_radiance` / `light_direction` / `light_is_directional` 与 `surface_albedo` / `surface_diffuse` / `surface_f0` / `surface_normal` / `surface_metallic` / `surface_roughness` / `surface_ao` / `surface_alpha` / `surface_emission`；共享数学/属性/采样节点在三个阶段均可用（`AllowLight`）。`ShaderGraphCompiler.RunLight` 生成 per-light 代码替换 GraphPBR 的 `//@@CUSTOM_LIGHT_BEGIN@@ … //@@CUSTOM_LIGHT_END@@` 块：预计算 `lcRadiance / lcDefaultDiffuse / lcDefaultSpecular`（内置 Cook-Torrance 默认值），输出 `(Diffuse + Specular) × lcRadiance`，未连线的 Diffuse/Specular 保持内置公式；Light 阶段纹理采样使用 fs_main 顶层预取的 `lightUvDx/Dy` + `textureSampleGrad`（cluster 循环为非一致控制流）；`time` 节点改为调用各模板的 `graph_time()`（PBR/Depth 返回 `frame.misc.x`，Shadow 返回 `shadow.params.z`，阴影 UBO 已写入 time）。
- **render_mode**：`ShaderRenderModes` 常量表 + `ShaderGraphData.RenderModes`（JSON `renderModes`，去重过滤未知项，未知项编译 Warning）；编译期常量 `GRAPH_UNSHADED / GRAPH_SHADOWS_DISABLED / GRAPH_AMBIENT_DISABLED / GRAPH_FOG_DISABLED` 注入 `//@@GRAPH_CONSTS@@` 并驱动 GraphPBR 分支（unshaded 输出 albedo+emission 并跳过光照/环境/雾）；`SceneRenderer.BuildGraphConfig` + `GraphRenderConfig` 解析 cull（覆盖材质 DoubleSided）/ blend（`blend_add|sub|mul` 强制进入透明队列，新增 `BlendKind.Multiply`/`Subtract`）/ depth_draw / depth_test_disabled；前向管线按需缓存变体（`ForwardKey`，字典存 `IntPtr` 因指针不能作泛型实参）。
- **几何 Pass 覆盖**：新增 `GraphCommon.wgsl`（`GraphMaterialUniforms` 抽出共用）、`GraphShadow.wgsl`（group0 ShadowUniforms 动态偏移 + group1 图材质 + group2 物体 + group3 蒙皮/morph，`vs_main` 含顶点位移与 `fs_cutout` 空洞抛弃）、`GraphDepth.wgsl`（group0 FrameUniforms，`vs_main` + `fs_cutout` + `fs_mask`）；`ShaderGraphCompiler.CompileGeometry` 只注入 Vertex/Fragment 两阶段；`SceneRenderer` 新增 `PL_GraphShadow` / `PL_GraphDepth`，`GetShadowPipeline/GetDepthPipeline/GetMaskPipeline` 按 (cull, cutout) 缓存。阴影级联/聚光阴影/选区遮罩循环在 `Material.Cfg.ForceGraphGeometry`（自定义顶点图 || Cutout || 显式 cull_*）时切到图管线并按 4/3 组重绑，否则沿用内置 Shadow/SelectionMask；`GpuFactory.CreateRasterPipeline` 新增 `keepFragmentWithNoTargets`（零颜色目标 + 仅 discard 的 void 片段着色器，用于 Cutout 阴影/深度）。
- **编辑器**：Shader Graph 工具栏三个阶段页签（Fragment 蓝 / Vertex 橙 / Light 绿，`SetGraphStage` 切到缺失输出的阶段自动 Ensure）；侧栏可滚动；Graph 总览新增 Lighting 摘要与 **Render Modes** 区块（Unshaded / Ambient Light Disabled / Shadows Disabled / Fog Disabled / Depth Test Disabled 勾选行 + Culling / Blending / Depth Draw 下拉 + `render_mode …` 文本），修改即 MarkDirty 并即时保存、Undo 覆盖；WGSL 预览在 Light 页签自动定位到 `lcDefaultDiffuse`；节点计数按 F/V/L 分类。
- **示例资产（`Tools/gen_r2_assets.py`，固定 GUID）**：`Assets/Shaders/Custom Light.shadergraph` + `Custom Light.mat`（Light 阶段 `albedo × floor(saturate(N·L)×bands)/bands` 色阶漫反射 + 内置高光）、`Unshaded Hologram`（`unshaded + blend_add + cull_disabled`，UV/Time 扫描线自发光）、`Displace Cutout`（顶点法线方向 sin 波动 + 程序化条纹 alpha，材质 Cutout）、`Inside Out`（`cull_front + unshaded`）。
- **测试与截图**：`--selftest` 43 项（新增 Light/render_mode/几何模板 GPU 校验、旧图内置循环不变、Light 节点阶段可用性、JSON 往返、BuildGraphConfig 各模式解析）；`--ui-test` 275 项（新增 400–413/450–451 阶段：三页签、Light 页签切换、节点菜单过滤、添加/连线 Light Color→Light Output Diffuse 的 WGSL 与 GPU 校验、删除恢复、Render Modes 勾选与下拉交互、save/load、清理还原）；`--render-test` 新增 `graph_stages` Golden（`Screenshots/render/graph_stages.png`）并校验 4 图 forward/geometry 编译与 Scene 视图选区遮罩渲染；`--demo-ui 28`（`Screenshots/shadergraph_light.png`）、`--demo-ui 29`（`Screenshots/graph_showcase_editor.png`）。
- **R4 时间性与后处理**（v0.22）：TAA（Halton 抖动 + 相机重投影 + 3×3 邻域 clamp）、直方图自动曝光（64-bin/32×18 瓦片 + 指数时间适应）、SSR、GTAO 风格 SSAO、`.cube` 3D LUT（`Assets/Luts/Film Warm.cube`，17³）、能量守恒 Bloom、Rendering Debugger 材质通道（1–7）；同时修复了此前 Tonemap 参数第二组 vec4 写错偏移导致中性/Reinhard 色调映射未生效的问题。`--render-test` 新增 `post_fx`（校验 SSR/TAA/AutoExposure 通道执行）与 `debug_view` 两个 golden，共 6 场景；`--selftest` 53 项；`--demo-ui 31`（`Screenshots/post_fx_editor.png`）。
- **R5 规模与 GPU 驱动**（v0.23）：GPU 顶点布局压缩为 36B/顶点（pos f32x3 + normal/tangent snorm8x4 + uv f32x2 + joints uint8x4 + weights unorm8x4，CPU `Vertex` 仍为 80B，`PackVertices`/`GpuVertexStride`）；静态 Standard 不透明物体自动 GPU 实例化（按 mesh+material+tint+CastShadows 分组、连续 ObjectUniforms 槽位、`objects` 存储缓冲 + `@builtin(instance_index)`，Standard/Shadow/PointShadow/DepthOnly 支持）；深度预通道（`DepthPrepass`，带微小正深度偏移避免与前向 FMA 差异产生斑点）+ 线性化 Hi-Z 深度金字塔（5 级 Rgba16float，`HiZDepth/HiZDown.wgsl` compute）+ GPU 遮挡测试（`HiZOcclusion.wgsl`，包围球 5-tap 测试，剔除后把间接参数 `instanceCount` 置 0）+ `DrawIndexedIndirect`；`LODGroup`/`LodLevel` 组件按投影屏幕高度自动切 LOD（`SelectLod/ApplySelection`/SwitchCount，序列化 + AddComponent 菜单）；`RenderSettings.HiZOcclusion/Instancing`，`RenderResult` 统计 InstancedGroups/SavedDrawCalls/OcclusionTested，`ReadOcclusionCount()` 读回剔除计数。`--render-test` 新增 `scale_plaza`（校验实例化 14 draw 合并、9 个间接槽、Hi-Z 剔除 5 个隐藏金球）与 `lod_switch`（近处 Torus 远处 Cube），共 8 场景；`--demo-ui 32/33`；`--selftest` 新增 LOD/顶点步长/默认开关 5 项。注：深度预通道 + `LessEqual` 前向绘制要求深度偏移，否则两套顶点着色器的 FMA 收缩差异会造成深度测试失败斑点。
- **R6 材质生态**（v0.24）：Shader Graph 新增 `shaderType: post`（`post_master` + `post_screen_uv/post_scene_color/post_scene_depth` 节点，`PostGraph.wgsl` 在 TAA 之后/Bloom 之前对 HDR 做全屏后处理，`Scene.Lighting.PostGraphGuid`/`RenderSettings.PostGraphGuid`）、`shaderType: sky`（`sky_master` + `sky_direction` 节点，`SkyGraph.wgsl` 驱动 Skybox 并通过 `fs_capture` 渲染 128×64 等距柱状环境图 → CPU `EnvironmentMapData.Build` 生成 SH9 辐照度 + 反射 Mip 链接入 IBL/雾，`Scene.Lighting.SkyGraphGuid`）；图级 `keywords` 编译期变体（`keyword_bool` 节点 → `GRAPH_KW_*` 常量，材质 `.mat` 的 `keywords` 选择变体，`GraphShaderGpu` 按变体键缓存模块/管线）；Custom Function 节点（内联 WGSL 函数体 `a,b,c -> vec4f`，`//@@FUNCTIONS@@` 注入 helper）；`DecalRenderer` 组件 + `Decals` 投影贴花通道（深度重建世界坐标、局部包围盒裁剪、Alpha 混合）；`ParticleSystem` 组件 + `Particles` 通道（`Particle.wgsl` 顶点着色器按 instance_index 解析式生成粒子运动与相机朝向公告板，加色/Alpha 两种混合）；`RenderPipelineAsset`（`.renderpipeline` 画质档位 Low/Medium/High/Ultra，`RenderSettings.ApplyQuality`，编辑器 `Assets/Settings/Default Pipeline.renderpipeline`）；Rendering Debugger 停靠面板（`debugger`：画质下拉、调试视图 0–7、TAA/SSR/自动曝光/3D LUT 开关、Post/Sky 图下拉、实时渲染统计）；JPG 纹理导入（`JpegCodec` 基线 SOF0 解码，`.jpg/.jpeg` 走纹理导入管线）。示例资产：`Film Post`/`Aurora Sky`/`Keyword Glow`（On/Pulse/Off 材质）/`Custom Function` 图与材质、`R6 Photo.jpg`；`--render-test` 新增 `material_showcase`、`sky_graph`（共 10 场景）；`--demo-ui 34`（`Screenshots/r6_debugger.png`）；`--selftest` 新增 15 项（post/sky/关键字/自定义函数/管线资产/贴花/粒子/JPG/面板）；展示场景新增 `Assets/Scenes/R6 Showcase.scene`。未实现：BC7/BC6H 块压缩编码（BC1/3/4/5 已有）。
- **专业测试场景（v0.25）**：删除此前程序化生成的 4 个展示场景（PBR Showcase / Graph Showcase / Lighting Studio / R6 Showcase，`EnsureShowcaseScenes` 同步移除），改为从 Khronos glTF-Sample-Assets 下载的专业测试资产并固化为真实场景资产：`Assets/Models/Sponza/`（Sponza 建筑基准场景：192,496 顶点 / 25 材质 / 69 张外部 JPG+PNG 贴图，52MB）与 `Assets/Models/DamagedHelmet|BoomBox|WaterBottle/`（3 个 Khronos PBR 测试模型，glb 内嵌 JPEG 贴图）。`GltfImporter` 扩展支持 JPEG：外链 `.jpg` 直接作为工程纹理资产引用，内嵌 JPEG 经 `JpegCodec` 解码后转码为 PNG 写入 `<模型目录>/Textures/`；DamagedHelmet 内嵌的法线贴图原为 Progressive JPEG，离线转为基线 JPEG 以匹配当前解码器。新场景：`Assets/Scenes/Sponza Atrium.scene`（Sponza 中庭视角：方向光级联阴影 + 暖色点光立方阴影 + Studio.hdr 环境光 + 高度雾 + SSAO/SSR/TAA + Film Post 图 + 漂浮尘埃粒子）与 `Assets/Scenes/PBR Lineup.scene`（受损头盔/BoomBox/水瓶置于高光反光地板 `Studio Gloss Floor.mat`，HDRI + SSR + TAA + Neutral + Film Warm LUT）；`SceneLighting` 新增可选编辑器视角提示 `view`（target/yaw/pitch/dist，仅 `.scene` 序列化），打开场景时自动套用（优先于布局恢复）。`--render-test` 新增 `sponza_atrium` 与 `pbr_lineup`（共 12 场景 Golden），`--demo-ui 35/36` 编辑器截图 `Screenshots/sponza_atrium_editor.png`、`Screenshots/pbr_lineup_editor.png`，`--selftest` 新增 7 项（Sponza 导入规模 / 65 张 JPG 资产 / DamagedHelmet 四槽贴图与转码 / BoomBox+WaterBottle / 新旧场景资产存在性）。
- **已知限制**：Light 阶段不能用 `dpdx/dpdy` 精确跟踪自定义 UV 采样（近似 mip）；阴影/深度/遮罩的 Cutout 片段用固定 V=(0,0,1) 评估图（仅用于 alpha，视向相关 alpha 在阴影中可能不同）；`blend_sub` 为 `dst - src`；未支持 `KHR` 无关项（与渲染无关）；post/sky 图与 Subgraph 留到 R6。

v0.19 R1 资产地基（Shader Graph schema 预留、glTF 2.0 全 PBR 贴图导入、程序化 PBR 参考资产、`--render-test` Golden 像素回归）（`--selftest` 扩至 31 项、`--render-test` 2 场景 PASS，`--gizmo-test` 60 / `--ui-test` 253 / 其余回归全部 PASS）：
- **Shader Graph schema 预留（R1-A）**：`ShaderGraphData.Version`（`CurrentVersion = 2`）+ `ShaderType`（`spatial` / 预留 `post`、`sky`），旧 JSON 缺省按 version 1 / spatial 读取；`ShaderStages.Known` 预留 `light` 阶段（编译器仍只支持 Fragment / Vertex）。`--selftest` 新增 4 项（写出 version/shaderType、旧 JSON 兼容、往返一致、保留项未启用）。
- **glTF 2.0 全 PBR 贴图导入（R1-B）**：`GltfImporter` 读取 `pbrMetallicRoughness.baseColorTexture / metallicRoughnessTexture`、`normalTexture`（含 `scale`）、`occlusionTexture`（含 `strength`）、`emissiveTexture` + `emissiveFactor` + `KHR_materials_emissive_strength`，采样器 wrap/filter 映射为导入设置（法线强制 NormalMap 线性数据，ORM 为 LinearData 不压缩）；内嵌 PNG（GLB bufferView）与 `data:` URI 抽取为 `<模型目录>/Textures/*.png`（确定性 GUID `MD5("orion-gtex:"+modelGuid+":"+key)`，meta 记录 `generatedBy`，重导入保留用户改过的设置并清理过期产物），外链 PNG 直接引用（`ExternalAssetGuid`，法线图自动写入 NormalMap 导入设置）；金属粗糙度 + 遮蔽按通道重打包为 `<Material>_ORM.png`（R=AO、G=roughness×roughnessFactor、B=metallic×metallicFactor、A=255）；`MaterialData.EmissiveMap` + Standard / Graph 材质第 4 贴图槽（`LMaterial` binding 5）与材质 Inspector 的 Emissive Map 行；`ImporterVersion = 8`。`--selftest` 新增 12 项（贴图抽取、GUID 稳定、ORM 通道、法线类型 BC5 等）。
- **参考资产与 Golden 回归（R1-C）**：`Tools/gen_pbr_assets.py` 程序化生成 `Assets/Models/OrionPBR/OrionPBR.gltf`（外链 4 贴图：阳极氧化合金球、拉丝铜方块、半透明发光全息面板）与 `Assets/Models/OrionOrb/OrionOrb.glb`（内嵌 PNG bufferView 的陶瓷金 torus knot）以及 `Assets/Materials/Studio Floor.mat`；`SceneRenderer.ReadbackFinal` 回读最终 LDR 帧缓冲；`EditorApp.RenderTest.cs` 实现 `--render-test` / `--render-golden`（1280×720 固定场景，meanAbs ≤ 1.5 且 changed>24 ≤ 1.5%，0 条 WebGPU 校验错误），基线 `Screenshots/render/pbr_showcase.png`、`orb_closeup.png`；`--demo-ui 27` 截图 `Screenshots/render/pbr_showcase_editor.png`。
- **顺带修复（UI 弹窗同帧误触）**：新增材质后 Inspector 资产选择弹窗变高、翻转到上方时会盖住打开它的输入框，而弹窗在打开当帧仍响应同一次鼠标按下 → 同帧点中列表行并立即关闭（`--hierarchy-test` 3 项、`--ui-test` 2 项回归）。`Gui.Hover` 现在让"本帧刚打开的弹窗"整帧惰性（`PopupState.OpenFrame == _frame` 时返回 false），下拉框在底部翻转时同样受益；两套测试恢复 PASS。
- **已知限制**：仅 PNG 贴图（JPEG 告警跳过）、`KHR_texture_transform` 仅 baseColor 的 scale/offset、`KHR_materials_unlit` 仅告警；ORM 导入为未压缩 RGBA8；ORM 因子烘焙进贴图后材质面板的 Metallic/Smoothness 标量不再单独作用于有 ORM 贴图的 glTF 材质；无外网，未使用 Khronos 官方样例模型，改用程序化生成的 PBR 参考模型。

v0.18 组件 Gizmos（Camera / Light / Collider 图标、范围线框与场景内拖拽编辑）并修复远距离缩放后场景变暗、Bilinear 过滤导致场景不渲染（`--gizmo-test` 扩至 60 项 PASS，`--selftest` 15 项，`--ui-test` 扩至 253 项 PASS）：
- **修复：任意贴图 Filter Mode 改为 Bilinear 后整个场景只剩 Gizmo 线框（WebGPU 校验失败）**：根因在 `GpuSamplers.Get`（`Orion.Rendering/GpuResources.cs`）——Bilinear 采样器为 `mag/min = Linear` + `mipmap = Nearest`，却仍把贴图导入设置里的 `MaxAnisotropy`（默认 4）传给 `createSampler`；WebGPU 规范要求 `maxAnisotropy > 1` 时 mag/min/mipmap 三个过滤器必须**全部**为 Linear，因此 Bilinear+Aniso>1 的采样器创建失败返回无效句柄，使用它的材质 BindGroup 非法，所有 PBR 渲染通道提交时崩坏（`In wgpuRenderPassEncoderEnd ... Command encoder is invalid`），只剩 UI 叠加层（图标/线框）——即截图中的"线框模式"。修复：`EffectiveAniso` 仅在 `Trilinear` 时应用 Aniso（Point / Bilinear 强制为 1，`KeyOf` 也按有效各向异性生成材质缓存键），并在 `createSampler` 返回 null 时记录警告并回退到 aniso=1 重试（防未来其他非法组合静默毒化整帧）。端到端验证：将场景地面 `Checker.png` 临时改为 Bilinear 渲染整帧正常且 0 条 WebGPU 校验错误；`--selftest` 新增 2 项（Trilinear/Bilinear/Point 采样器创建 + 无校验错误），`--ui-test` 纹理导入阶段新增 3 项（Bricks 切到 Bilinear 后设置保存、0 校验错误、场景持续渲染）。注意：Bilinear（双线性 + 最近邻 Mip）本身不支持各向异性过滤，导入设置中的 Aniso Level 仅对 Trilinear 生效。
- **修复：镜头拉远后地面/场景发暗发蓝（渲染 bug）**：`Standard.wgsl` / `GraphPBR.wgsl` 计算平行光阴影时，当片元视图深度 `>=` 最后一级级联的覆盖距离（默认 `ShadowDistance = 45`）把 `shadow` 设为 `0.0`，等价于把太阳光完全关掉；镜头滚轮拉远后整个 34×34 地面都超过 45m，于是只剩环境光 + 点光源 → 画面呈图片中的深蓝色梯形。现改为 `shadow = 1.0`（超出阴影距离的区域照常被太阳照亮，只是不再有实时阴影）。同时发现 `Assets/Textures/Checker.png.meta` 被改成了 `Filter = Point` + `Mipmaps = false`（地面贴图在远处严重摩尔纹/斜纹），已恢复为默认 `Trilinear` + 开启 Mipmap（Aniso 4），远景地面恢复平滑；如为有意测试 Point 过滤可在 Texture Inspector 中改回。验证截图：`Screenshots/zoom_out_lighting.png`（`--demo-ui 22`）。
- **组件 Gizmos 视觉与点选**：新增 `src/Orion.Editor/ComponentGizmos.cs`；Camera / Light 图标（固定屏幕尺寸徽标 + 点击选中 + 选中标签）、选中对象的视锥 / 点光范围球 / 聚光内外锥 / 平行光方向射线；所有碰撞体线框（Box/Sphere/Capsule/Mesh，Trigger 青色，未选中暗色、选中高亮）；Scene 子工具栏 `Gizmos` 开关（持久化 `gizmos`）。
- **场景内编辑手柄**：Camera FOV（或正交尺寸）+ Far Clip；Point Range；Spot Range + Outer Angle + Inner Angle；Box 六面 Size（对侧固定、Center 跟随半量）；Sphere Radius；Capsule Radius + Height（底盖固定、Center 跟随半量）。相对轴拖拽、悬停/拖拽数值气泡、统一合并 Undo；组件手柄在鼠标直按时优先于变换 Gizmo 的轴（`GizmoController` 在 `ComponentGizmos.Hovering` 时跳过自己的悬停/起拖），变换 Gizmo 拖拽期间组件手柄保持被动。
- **测试与截图**：`--gizmo-test` 新增 44 项组件 Gizmo 端到端检查（Box / Sphere / Capsule / Point / Spot ×3 / Camera ×2 的悬停→拖拽→数值/几何不变量断言→Undo，另含图标点击选中、Gizmos 开关），共 60 项 PASS；`--selftest`（15 项，含 Bilinear 采样器校验回归）、`--dock-test`、`--hierarchy-test`、`--input-test`、`--resize-test`、`--ui-test`（253 项，含 Bilinear 场景渲染回归）全部 PASS；新增 `--demo-ui 22..26` 与截图 `zoom_out_lighting.png`、`gizmo_camera.png`、`gizmo_spot_light.png`、`gizmo_point_light.png`、`gizmo_box_collider.png`。

v0.17 动画 P2 收官：FABRIK 多骨 IK、自动贴地打磨、程序化二级运动/布娃娃、骨骼重定向、Motion Matching、Morph/Blendshape 全链路与物理射线（`ANIMCORETEST` 扩至 226 项全部 PASS，`--ui-test` 250 项保持 PASS）：
- **多骨 IK（FABRIK）**：`Orion.AnimationCore/IK.cs` 新增 `FabrikJob`（沿父链构建任意长度骨链、超距伸直、前后迭代保持骨长、`Weight` 混合目标、`PropagateToDescendants` 子树跟随）；`MultiBoneIKConstraint` 组件（RootJoint/TipJoint/TargetPath/TargetOffset/TargetPosition/Iterations=12/Tolerance=0.002/Weight）+ Inspector + Add Component `Multi Bone IK` + SceneSerializer；`IKConstraintSolver` 在模型空间解析目标并求解后回写旋转。
- **自动贴地打磨**：`FootGrounderConstraint` 新增 `HipJoint` / `MaxPelvisDrop` / `FootRotationWeight` / `FootUpAxis` / `WorldUp`；`IKConstraintSolver` 在脚部吸附后按需沿 `WorldUp` 下沉骨盆子树（仅平移、夹取最大下沉量并标记 `FlagTranslation`），并按落点法线把脚掌上轴旋转对齐（按权重 Slerp 后传播到脚趾），射线方向与修正统一使用 `WorldUp`。
- **程序化二级运动（SpringBones）**：`SpringBoneConstraint`（TipJoint 向上取 `BoneCount` 个关节、`Stiffness` / `Damping` / `Gravity` + `GravityDirection` / `Weight`）——世界空间 Verlet 弹簧链（重力 9.81 × Gravity、阻尼、拉向动画位置的刚度、两轮骨长约束），按旋转差 Slerp 回姿态；`IKConstraintSolver.Apply` 新增 `dt` 参数并贯穿 `AnimatorRuntime`/`AnimatorControllerRuntime.PostProcessPose`/编辑器预览。
- **程序化布娃娃（Ragdoll）**：`RagdollConstraint`（RootJoint、Blend、Gravity、Damping、Iterations、CollideGround、CollisionRadius、RayUp/RayLength、LayerMask）——根子树全关节世界空间 Verlet 粒子 + 父骨长度约束 + `SceneRaycast` 碰撞体约束与地面钳制（消除穿地反弹速度），按主孩子位置重建旋转并按 `Blend` 与动画姿态混合，同步根平移并标记 `FlagTranslation`。
- **骨骼重定向**：`Orion.AnimationCore/Retargeting.cs`（`SkeletonRetargetMap.BuildByName` 按名/显式 override 映射；`PoseRetargeter.Retarget` 传递 rest-pose 相对模型空间旋转 delta，平移 delta 按目标/源 rest 高度比缩放）与 `Orion.Animation.SkeletalRetargeter.RetargetClip`（逐帧采样源剪辑，导出目标骨骼路径的 Rotation/Translation 轨并复制 Events）。
- **Motion Matching**：`Orion.AnimationCore/MotionMatching.cs`（`MotionMatchingConfig`、`MotionMatchingDatabase.Build/BuildQuery/Search`：关键关节局部位置/骨架高度 + 根速度 + 轨迹步长偏移特征，加权均方差 + 同剪辑时间连续性偏置）与 `Orion.Animation.MotionMatchingPlayer`（Build/SetState/Update/Evaluate，按期望局部速度搜索，最佳帧变化超过 `SwitchThreshold` 时按 `BlendDuration` 交叉淡化）。
- **Morph / Blendshape 全链路**：`MeshData.MorphTargets`（`MorphTarget{Name, PositionDeltas, NormalDeltas}`，`.mesh` 产物 v3）；`GltfImporter` 读取 `primitives[].targets` 的 POSITION/NORMAL delta 与 `extras.targetNames` 并全局合并（缺失目标的 primitive 补零），`weights` 动画通道生成 `AnimationClipData.MorphTracks`；`AssetDatabase` ImporterVersion 6 触发重导入、`.model` 产物 v2 保存 morph；`SkinnedMeshRenderer.MorphWeights` + `MorphTrackApplier.Apply` 运行时按轨写入；GPU 新增每视图 `MorphBuf`（262144 vec4 / 4MB，按模型 GUID 上传每目标 `vc×2` vec4 的位移/法线 delta），`ObjectUniforms.P1 = (morphBase, morphTargets, morphVerts, 0)`、`P2/P3` 为 8 个权重，`Standard.wgsl`/`GraphPBR.wgsl`（group3 binding10）与 `Shadow`/`DepthOnly`/`SelectionMask`（group2 binding1）在顶点着色器蒙皮前叠加 morph；SkinnedMeshRenderer Inspector 显示前 8 个 `Morph <名称>` 滑块。
- **物理射线**：`PhysicsWorld.Raycast(origin, direction, maxDistance, out RaycastHit hit, filter, layerMask)` 基于 BEPU `Simulation.RayCast` + `IRayHitHandler`，`RaycastHit` 增加 `Normal`，通过碰撞体映射返回命中的 `GameObject` / `Point` / `Normal` / `Distance`，支持静态/动态/运动学碰撞体、`filter` 与层掩码。
- **测试**：新增 53 项（P2ConstraintTests 20：FABRIK 5、贴地打磨 5、SpringBone 5、Ragdoll 4、序列化 1；RetargetTests 10；MotionMatchingTests 11；MorphTests 8；PhysicsRayTests 4），共 226 项在 Release 与 Debug 均 PASS；`--ui-test` 250 项 PASS；`--demo-ui 19/20/21` 截图保持通过，morph 重导入后的场景渲染经 `Screenshots/morph_check.png`、`morph_scene.png` 验证无 WebGPU 校验错误。

v0.16 Additive 层、跨层相位同步、混合树事件帧、SceneRaycast 与自动贴地 FootGrounderConstraint（`ANIMCORETEST` 扩至 173 项全部 PASS，`--ui-test` 250 项保持 PASS）：
- **Additive 层与 SyncPhase**：`ControllerLayer.Mode`（Override/Additive）与 `SyncPhase`（JSON `mode`/`syncPhase`）；Additive 层按相对绑定姿势的旋转/平移/缩放差值叠加到基础层（`weight × mask` 缩放），支持与基础层不同的混合树与状态；SyncPhase 层当前状态的归一化相位直接镜像基础层相位并触发本层主导剪辑事件；Animator 面板层属性新增 Mode 下拉与 `Sync Phase to Base Layer` 开关。
- **混合树事件帧**：1D/2D 混合树状态按主导子剪辑（1D 权重 ≥ 0.5 一侧 / 2D 最近子剪辑）触发 `events`，`CompiledBlendClip` 记录 `ClipGuid`。
- **SceneRaycast**：`Orion.Core/Scene/SceneRaycast.cs` 轻量几何射线检测（Box OBB 旋转/缩放、Sphere、Capsule 包围盒、`layerMask`、`ignore` 自身与子树），无需物理模拟。
- **FootGrounderConstraint**：左右脚关节路径、FootOffset、SnapDistance、RayUp/RayLength、Weight、LayerMask；`IKConstraintSolver` 逐脚向下射线并将可达脚位吸附到落点（双骨 IK 保留膝盖方向，摆动期跳过、陷入地面夹取修正、权重缩放）；Inspector/AddComponent/SceneSerializer 接入。
- **测试**：新增 25 项（Additive/JSON 模式/SyncPhase/混合树事件 7 项；SceneRaycast OBB/球/层/忽略 5 项；双脚不同地面高度贴地/Offset/Weight/图层/启用开关/Snap 夹取/屈膝下吸与摆动跳过/序列化 13 项），共 173 项 Release/Debug PASS；`--ui-test` 250 项 PASS。

v0.15 IK 约束组件、状态机多层 + Avatar Mask、事件帧编辑 UI、控制器 Undo/Redo、并行更新与动画 LOD（`ANIMCORETEST` 扩至 148 项全部 PASS，`--ui-test` 250 项保持 PASS）：
- **IK 约束组件化**：`TwoBoneIKConstraint` / `LookAtIKConstraint`（Orion.Core 组件 + SceneSerializer + Inspector + Add Component 菜单）；`IKConstraintSolver` 作为 Animator 后处理（`AnimatorControllerRuntime.PostProcessPose` 钩子 + 单剪辑路径 + 编辑器 Animator 预览统一接入），目标/极向量可由场景 Transform 路径或模型空间坐标指定，修改后的旋转通道自动纳入写回；`AnimatorRuntime` 单剪辑写回改为带旧通道复位的 `WriteMasked`。
- **状态机多层 + Avatar Mask**：`ControllerLayer` 数据模型与 JSON、`AnimatorControllerData.Layers/AddLayer/RemoveLayer`；`AnimatorControllerRuntime` 重构为每层独立状态机（基础层 + 覆盖层，共享参数、各自事件/过渡/AnyState），逐通道按 `weight × mask` 叠加；`CrossFadeLayer` 与层查询 API；Animator 面板层下拉、层属性（名称/权重/遮罩/删除）与按层编辑状态图/状态/过渡。
- **编辑器完善**：AnimationClip 资产 Inspector 新增 Events 编辑区（增删改时间/名称，写回 `.anim`，Undo + 预览刷新）；`UndoKind.Controller` 接入控制器保存前后快照（Ctrl+Z/Y 恢复并重载面板/预览）；Animator 面板与 Animator Inspector 保持兼容。
- **性能调度**：`AnimationSystem.ParallelUpdate`（准备阶段顺序执行，随后 `Parallel.For` 并行多角色 Update+Evaluate）；`AnimationSystem.AnimationLod`（`LodViewPosition` / `LodNearDistance` / `LodFarDistance`，每帧 / 每 2 帧 / 每 4 帧节流，首帧必更新）。
- **测试**：新增 28 项（IK 组件 14 项：脚部双骨 IK 到目标 Transform / 极向量 / 权重 / 禁用 / 模型坐标回退 / 头部注视 IK / 最大角度 / Pole 滚转 / 控制器 PostProcessPose 钩子 / SceneSerializer 往返；多层 10 项：JSON 往返、层辅助方法、遮罩子树与精确路径、权重混合、层独立过渡与共享参数、CrossFadeLayer、空遮罩匹配、层切换复位；系统 4 项：顺序基线、8 角色并行结果一致、LOD 距离节流、关闭 LOD 恢复）；共 148 项 Release/Debug 全部 PASS；`--ui-test` 250 项 PASS；`Screenshots/animator_panel.png` 刷新显示层选择器。

v0.14 动画状态机（Animator Controller）+ 事件帧 + 根运动 + 二进制缓存 + Animator 编辑器面板（`ANIMCORETEST` 扩至 120 项全部 PASS，`--ui-test` 250 项保持 PASS）：
- **状态机数据与资产**：新增 `AnimatorControllerData`（参数 Float/Int/Bool/Trigger、状态 + 单剪辑/1D 阈值树/2D 反距离树 motion、过渡 + AND 条件/ExitTime/交叉淡化时长/CanTransitionToSelf、默认状态、节点坐标，含 `RenameParameter/RenameState/RemoveParameter/RemoveState/AddTransition/Normalize` 等维护工具与 JSON 往返）；`AnimationClipData` 增加 `events` 事件帧（`AnimationClipEvent{Time,Name}`，JSON `events`，Clone 保留）；`Animator` 组件新增 `ControllerGuid` 与 `ApplyRootMotion`（SceneSerializer 读写并兼容旧场景默认值）；`AssetDatabase` 新增 `.controller`（`AssetKind.Controller`）的 `CreateController/LoadController/SaveController`，缓存键 `ctrl:` 在保存/替换/重导入/刷新时失效。
- **运行时**：`SkeletalRig` 统一骨架映射（`Skeleton` 子层级 DFS → pre-order 关节，绑定姿势优先 `ModelAsset.Bones`，路径解析一次含模型根回退，按剪辑引用弱缓存编译结果）、`SkeletalClipCache` 磁盘缓存（`Library/Artifacts/AnimCache/<clip>_<skeletonStamp>.animc`，源文件 mtime+size stamp 与骨架 stamp 校验，损坏缓存自动重编修复）、`AnimationBinary`（ORAC 二进制读写，拒绝坏 magic/截断数据）；`SkeletalClipPlayer` 重构为 `SamplePose/WriteAnimatedChannels` 分离；`RootMotion.Apply`（骨架根关节增量→Animator Transform，根关节固定绑定姿势）与 `AnimationEventDispatch`（秒/归一化时间事件帧、循环回绕、边界容差）；`AnimatorControllerRuntime` 实现归一化相位状态推进、条件判断、Exit Time、AnyState（含 CanTransitionToSelf 与触发器消费）、双状态交叉淡化、1D/2D 混合树归一化混合、手动 `CrossFade/Play`、参数读写代理、事件帧、根运动、状态切换后旧通道复位；`AnimatorRuntime` 接入 Controller（优先于 `ClipGuid`）并给单剪辑路径补上事件帧与根运动，`AnimationSystem` 自动驱动。
- **编辑器**：Dock 新增 `animator` 面板（`PanelsAnimator.cs`）：参数/状态左列、可拖拽状态图（Any State 节点、过渡箭头/自环、当前状态高亮）、状态与混合树属性编辑、过渡/条件编辑、即时保存与编辑模式预览播放（`EditorApp.Animator.cs`，工具栏目标模型切换）；Assets 菜单新增 `Create Animator Controller`；Project 面板双击 `.controller` 打开 Animator 面板与资产 Inspector（控制器摘要 + Open Animator）；Animator 组件 Inspector 增加 Controller 资产槽、Apply Root Motion 开关、Edit Animator / Edit Animation 按钮，多选 Inspector 同步；新增示例资产 `Assets/Controllers/RobotLocomotion.controller` 与 `--demo-ui 19/20/21` 截图（`Screenshots/animator_panel.png`、`animator_transition.png`、`animator_docked.png`）。
- **测试**：`tests/Orion.AnimationCore.Tests` 新增 55 项（JSON 往返与重命名/清理、默认状态与归一化时间采样、条件交叉淡化进度/姿态、Exit Time、AnyState 顺序/触发器消费/CanTransitionToSelf、Int/Bool 条件、1D/2D 混合树权重、事件帧含循环与单剪辑路径、根运动平移/旋转/关闭/旧通道复位、二进制往返与损坏数据、磁盘缓存命中/失效/损坏恢复、临时工程的 `.controller`+`AnimationSystem`+缓存端到端）；共 120 项在 Release 与 Debug 全部 PASS；`--ui-test` 250 项 PASS。

v0.13 自研 OZZ 风格骨骼动画库 `Orion.AnimationCore` 并接入引擎（`ANIMCORETEST` 65 项全部 PASS，`--ui-test` 250 项保持 PASS）：
- **新增项目 `src/Orion.AnimationCore`**（加入 `Orion.sln`，放到 `src` 解决方案文件夹）：不依赖场景/资产，仅引用 `Orion.Core` 数学类型。`Skeleton`（pre-order 关节/父索引/绑定姿势，构造时校验父索引在前）；`LocalPose` / `ModelPose`（扁平连续数组，调用方持有缓冲，运行时零分配）；`Animation`（压缩剪辑：固定帧率帧网格、SoA 扁平打包数组、按通道首尾帧区间）。
- **离线工具链（`AnimationBuilder` + `RawAnimation`/`RawChannel`）**：固定帧率烘焙（默认 30Hz）；四元数 smallest-three 32bit 量化（`QuaternionCodec`，最大分量省略 + 10bit×3 定点）；平移/缩放按通道 min+extent 做 uint16 范围量化；常量通道折叠单 key、首尾静态帧裁剪（保留变化前一帧/尾段起始帧，边界仍连续插值）；重复关节轨道报错；输出 `RawSizeBytes` / `DataSizeBytes` / `CompressionRatio` 统计。
- **运行时作业**：`SamplingJob`（O(1) 帧索引、Slerp/线性插值、零分配、只写有轨道的关节）；`LocalToModelJob`（单次线性遍历生成模型空间 TRS + TRS 矩阵）、`ModelToLocalJob`（往返一致，非均匀缩放亦可）；`PoseBlender`（`Blend`、`MixNormalized` 归一化多剪辑混合、`MakeAdditive`/`Add`、`BlendLayers` 分层+逐关节掩码）；`TwoBoneIKJob`（解析解、极向量、超限夹取、权重混合目标、末端子树刚性跟随、校验直接父子链）；`AimIKJob`（前向轴 + 极向量 roll 控制）与 `LookAtIKJob`（注视/最大角度限制）；IK 修改模型空间旋转并同步旋转子树（旋转/位置），保证 `ModelToLocalJob` 后子骨局部旋转不变。
- **移植进引擎**：`Orion.Animation` 引用 `Orion.AnimationCore`；新增 `SkeletalClipCompiler`（`AnimationClipData.SkeletonTracks` → `RawAnimation` → 压缩 `Animation`，按剪辑采样率/默认 30Hz 烘焙）与 `SkeletalClipPlayer`（`Skeleton/<path>` 层级映射为 `Skeleton`，绑定姿势优先取 `ModelAsset.Bones`；路径解析一次；`Sample(time)` 采样并只回写剪辑实际驱动的 T/R/S 通道；暴露 `ModelSpacePose`/`UpdateModelPose`/`WritePoseToTransforms` 供 IK 回写）。`AnimatorRuntime.Evaluate` 的骨骼剪辑分支切换到该播放器（按剪辑实例+根缓存，切换/重载自动重建；构造失败回退旧 `SkeletalPose.Apply`），旧曲线剪辑继续走 `PoseBuffer`/`BlendTree1D`；`SkeletalPose`、`CountResolved`、`AnimatorRuntime`/`AnimationSystem` 公共 API 保持兼容。
- **测试 `tests/Orion.AnimationCore.Tests`**（加入 `Orion.sln` 的 `tests` 解决方案文件夹，`dotnet run --project tests/Orion.AnimationCore.Tests -c Release`，65 项）：骨架/姿态基础；采样精度（合成曲线平移误差 ~1.9e-5、旋转 ~0.11°，1 rev/s 快速旋转 ~0.14°）；静态裁剪边界连续性；真实 `RobotExpressive/Animations/Idle.anim` 编译（81 帧/24Hz、7452B→2560B / 34.4%、6 轨/6 关节、全程对拍旋转误差 ≤0.14° / 平移 ≤8.5e-5）；局部↔模型往返与矩阵比对；混合/掩码/归一化/叠加/分层；双骨 IK 到达/保长/极向量/权重/超限/非法链；瞄准与注视 IK；引擎播放器、IK 回写、`AnimatorRuntime` 委托与真实 Idle 驱动骨骼；74 关节三通道最坏情况基准（Release：采样 14–17µs、混合 1.0µs、Local→Model+矩阵 2.7µs、1000 次采样+混合 0 B 托管分配，压缩 41.8%）。

v0.5.3 Inspector 资产槽改为真正的下拉选择 + 真实输入路径回归（`--hierarchy-test` 132 项 + 新增 `--input-test` 全部 PASS）：
- **资产引用槽可下拉选择**：`AssetRefField` 替换 Mesh / Material / Controller 槽（单对象与多选检查器均生效）——单击字段弹出下拉列表（`Locate '…' in Project` 行、`None (…)` 行、全部兼容资产按名排序，当前值高亮 + ✓），点击即赋值并支持 Undo；字段右侧新增 **◎ 定位按钮**：点击在 Project 面板 ping/高亮当前资产（保留 v0.5.2 的定位体验，不再占用字段单击）；拖放赋值不变。
- **新增 `--input-test` 真实输入路径回归**：向窗口 `PostMessage` 真正的 Win32 消息（Silk.NET 在帧间派发，和物理键鼠时序一致，覆盖此前合成测试跳过的事件队列路径）——真实鼠标点击 Tag/Light Type 下拉并选项、F2 重命名 + WM_CHAR 逐字输入 + Enter 提交、材质贴图下拉选择并写回 `.mat`、菜单栏 Help 下拉执行；并在默认布局与用户布局下均验证通过。确认 Tag / Layer / Light Type 下拉、贴图列表、菜单弹出层在真实输入下工作正常。
- `--demo-project 3` 新增资产下拉实拍 `Screenshots/asset_picker.png`；`project_ping.png`、`editor_scene.png`、`editor_play.png` 刷新；`--hierarchy-test` 新增 17 项（下拉打开/列出 Gold/Locate 行、选择 Gold 赋值并保持、Undo 还原、选择 None 清空、Undo 还原、点击 Locate 行 ping 当前资产且 Inspector 不变；定位按钮 ping 用例同步更新）。

v0.5.2 Project 面板与 Inspector 的资产选择行为（`--hierarchy-test` 扩至 115 项，全部 PASS）：
- **单击资产 = 只在资产面板高亮**：Project 网格单击改为 `SelectProjectAsset`（仅更新 `ProjectSelected` 高亮 + 底部路径条 + 网格自动滚动到该单元），不再切换 Inspector。
- **双击资产 = 在 Inspector 中打开**：`OpenAssetInspector`（材质/模型/贴图/动画/场景），文件夹进入、场景加载、动画同时打开动画面板；选中 GameObject 时自动退出资产检查器（`SelectedAsset` 与 `SelectedObject` 互斥）。
- **点击 Inspector 的 Mesh / Material / Controller 槽 = 在 Project 面板 Ping 定位**：新增 `PingAsset`（单对象与多选检查器统一）——激活 Project 标签、切到资产所在文件夹、清空搜索过滤、滚动网格使单元可见、绘制约 1.4s 的琥珀色脉冲高亮框；Inspector 不变。`PingAsset(string guid)` / `PingAsset(AssetEntry)` 可在其他面板复用；`RefreshAssets`（F5）后按 GUID 重新解析已选/高亮/Ping 的资产引用。
- 新增 `--demo-project <0..2>` 演示模式与 `Screenshots/project_ping.png` 实拍；`--hierarchy-test` 新增 16 项（Project 单击仅高亮、双击打开材质、对象/资产检查器互斥、点击 Inspector Material 槽 ping Copper、切换文件夹/清搜索/激活标签、网格滚动定位、Mesh 槽 ping Torus）。

v0.5.1 交互修复与多选编辑（`--hierarchy-test` 扩至 99 项、`--selftest` 13 项，全部 PASS）：
- **修复真实鼠标/键盘输入丢失（根因级）**：窗口事件（滚轮、字符输入、F2/Backspace/Enter/方向键等按键事件、双击）在帧间到达，而 `UIInput.BeginFrame` 每帧把它们清空，导致真实使用时**滚轮、F2 重命名、所有文本框输入、双击**都无效（合成脚本因在 BeginFrame 之后调用而未暴露）。现 `UIInput` 在帧间把事件排队并在下一帧 `BeginFrame` 合并（`--selftest` 新增 3 项队列校验）。
- **滚动条可用**：`Gui.EndScroll` 滚动条重写——滑块命中区加宽到 14px、支持拖动滑块、点击轨道空白把滑块跳到指针处并继续拖动；去掉滚轮在 Begin/EndScroll 重复应用的问题；`Gui.TryGetScrollBar` 暴露滑块/轨道矩形供测试。
- **多选：Scene 视图整体变换**：`GizmoController` 支持多选——Center 模式下 Gizmo 显示在**整个选区包围盒中心**（Pivot 模式为活动对象轴心）；Move 给每个选中对象施加相同世界增量，Rotate 以 Gizmo 中心整体旋转，Scale 围绕中心整体缩放；单对象旋转/缩放行为保持不变；`SelectionMask` 渲染所有选中对象的轮廓。
- **多选：Unity 风格 Inspector**：`DrawMultiInspector` 重写为"`N Objects selected` + Transform 多对象编辑（世界增量/旋转增量/缩放比例应用到全部）+ 共有组件共享编辑（Mesh Filter、Mesh Renderer、Light、Camera、Animator、Rigidbody、各 Collider，修改同时作用于所有选中对象，X 从所有对象移除）"。
- **粘贴语义**：`Ctrl+V` / Edit ▸ Paste / 右键 `Paste` 默认粘贴到**当前选中 GameObject 的子级**（未选中时粘贴到根）；新增 `Paste As Sibling` 保留同级粘贴；`PasteIntoSelection()` 统一入口。
- 新增 `--demo-hierarchy 5` 多选实拍 `Screenshots/hierarchy_multi.png`；`hierarchy_context_menu.png` 更新。

v0.5 层级面板完整重写（Unity 风格，`--hierarchy-test` 80 项端到端检查覆盖）：
- **全新 Hierarchy 面板**（`PanelsHierarchy.cs` + `EditorApp.Hierarchy.cs`）：场景标题行（折叠/计数/右键菜单）、树形折叠（`Alt`+点击递归展开收起、双击切换）、按类型区分的扁平图标与失活变暗、单选 / `Ctrl` 单击 / `Shift` 区间 / `Ctrl+A` 多选（Scene 视图 `Ctrl`+点击同步）、`F2` 内联重命名（`Esc` 取消、点击别处提交、可撤销）、右侧激活勾选框。
- **拖拽重排与改父级**：行上/下四分之一显示插入线做同级排序、行中央整行高亮成为子级、树底部空白处拖到根节点末尾、多选整体拖动、悬停折叠父级自动展开、边缘自动滚动、非法落点（自身后代）拒绝；保持世界变换并入 Undo。修复 `Transform.SetParent(worldPositionStays=true)` 在根↔子级之间不保持世界变换的缺陷（含世界缩放补偿）。
- **剪贴板与右键菜单**：Cut / Copy / Paste（同级紧随其后）/ Paste As Child / Duplicate / Rename / Delete / Create Empty(Child) / Set as First·Last Sibling / Activate / Expand·Collapse Children / Select Children·Descendants / Frame Selected；菜单按窗口边界自动翻转。
- **搜索过滤**：放大镜搜索框实时过滤（名称子串、多词 AND、`-` 取反、`t:` 类型、`tag:`、`layer:`），保留祖先链、黄色高亮命中字符、清空按钮；无结果提示。
- **键盘导航与滚动**：`↑/↓/Shift+↑↓`、`Left/Right`（折叠/回到父级/展开/进入首个子级）、`Home/End`、`Ctrl+A`；选中/重命名/粘贴后自动滚动到可见。
- UI 库补充：`Gui.EditingText`（实时读取内联编辑文本，用于边输入边过滤）、`Gui.SetScrollY/GetScroll`（自动滚动到目标行）。
- 新增 `--demo-hierarchy <0..5>` 视觉演示模式与 3 张实拍截图（`hierarchy_drag.png` / `hierarchy_search.png` / `hierarchy_context_menu.png`）；五套回归（hierarchy / self / gizmo / dock / resize）全部 PASS。

v0.4.1 选中效果改为真实轮廓描边：
- Scene 视图中"选中物体"不再画矩形框/括号，而是渲染**贴着物体轮廓的橙色描边**（Unity 风格）：新增两个渲染 Pass —— `SelectionMask` 把选中网格渲染成全分辨率 R8 蒙版（复用帧/物体动态 UBO，无深度测试以避免两次独立编译着色器的深度差异产生噪点），`SelectionOutline` 对蒙版做双环 8 向膨胀（内环锐利描边 + 外环柔和光晕）并与 FXAA 结果混合输出到独立持久纹理（FXAA 与描边输出分别跟踪释放，`--resize-test` 验证无泄漏）；仅 Scene 视图生效、Game 视图与 Play 模式不显示。
- 移除此前 UI 层的发光矩形 + 四角括号选中框。

v0.4 界面观感更新：
- **全新层级图标（扁平线性风）**：不再所有物体都用同一个立体方块——按对象类型/基础体形状区分：方盒（等距线框）、球（圆环+高光点）、圆环（同心环）、平面（平行四边形+网格线）、圆柱（柱体线框）、灯光（灯泡线框）、相机（机身+镜头线框）、空物体（菱形空心）、分组（菱形实心点）；选中态提亮。检查器对象槽位与资产缩略图占位图标同步改为同风格。
- **全新选中指示**：Scene 视图中选中物体由"三维包围盒线框"改为**柔和橙色外发光边框 + 四角加粗括号**（围绕投影后的包围范围，自动裁剪到视口内）。
- **字体清晰度修复**：此前字形四边形按亚像素浮点坐标绘制，被双线性采样糊化；现在所有文本逐字形**对齐到整像素**（图集按纹素 1:1 采样），文字边缘明显更锐利。
- 回归测试隔离：`--gizmo-test` 启动时在内存中重置停靠布局与相机姿态，不再受用户持久化布局影响。

v0.3.3 停靠罗盘位置修正：
- 五向停靠罗盘改为**显示在目标面板的正中心**（此前锚定在光标旁，容易偏离目标面板）；按钮方向与面板半区/中央落点天然一一对应，指向哪边就高亮哪边。
- 修正测试脚本在相邻手势落点接近时会误触发"双击最大化"的偶发问题（合成输入显式重置点击历史，双击回归测试显式开启双击），`--dock-test` 连续多次稳定 PASS。

v0.3.2 Visual Studio 风格拖放体验（`--dock-test` 覆盖）：
- 拖动标签时出现**跟随光标的面板幽灵预览**（半透明窗口，带标题栏/强调色条/内容骨架）。
- 停靠指示改为 **VS 同款五向罗盘**（上/左/中/右/下 5 个迷你窗口图标按钮，选中项蓝色高亮，悬浮有 hover 态）：指针悬停目标面板即弹出并锚定在光标旁，可用鼠标直接点选任一方向按钮决定落点；仍保留面板半区的淡蓝落点预览。
- 罗盘会话：指针在目标面板与罗盘按钮之间移动不会切换目标；移出两者才取消；拖浮动窗口到面板上同样弹出罗盘并可停靠。
- 自动化：手势引擎支持"按住不放"，`--dock-test` 新增"按住拖到面板 → 瞄准罗盘 Bottom 按钮 → 松手，Project 落在 Scene 正下方"验证。

v0.3.1 停靠指示改进（`--dock-test` 覆盖）：
- 落点判定改为**指南针式方位**（指针相对面板中心的归一化方向）：中央 42% 区域 = 加为标签，否则按主轴方向决定左/右/上/下，不再出现"指向左边却高亮上边"的错位。
- 指示高亮与最终落点严格一致：高亮**整半块面板**（不是局部猜测区域）+ 方向箭头文字徽章；松手后 50/50 平分，新面板落在所指示的那一半。
- 修复：在自身标签组中央松手不再误生成浮动窗口；浮动窗口拖动到面板上时同样显示指示并可停靠；浮动窗口拖拽在松手帧正确判定落点。

v0.3 更新（由 `--dock-test` / `--resize-test` 端到端测试覆盖）：
- **Unity 风格 Dock 布局系统**：可自由拖拽停靠标签（中心合并 / 四向分屏）、浮动窗口（移动 / 缩放 / 双击停靠回）、双击最大化、关闭/重开面板、分隔条拖拽、布局持久化。
- **Scene 相机自由移动**：RMB 原地旋转 + WASD/QE 飞行、Alt+LMB 环绕、Alt+MMB 推拉、MMB 平移、滚轮缩放、Hand 工具拖拽、F 聚焦；相机状态持久化。
- **修复窗口缩放时显存泄漏/OOM**：聚光灯阴影视图每帧新建却未释放（约 4MB/帧），以及改变窗口尺寸时瞬态纹理池无限增长；现在所有持久输出统一回收、目标尺寸变化时清空瞬态池，`--resize-test` 验证空闲与连续缩放期间纹理数/显存零增长且无校验错误。
- 性能小修：渲染/绑定组标签改用缓存 UTF-8，避免逐帧原生字符串泄漏；状态栏显示当前存活 GPU 纹理数。

v0.2.1 修复（由 `--gizmo-test` 端到端测试定位并覆盖）：
- **Gizmo Move/Scale 拖不动**：反投影误用仿射版 `MultiplyPoint3x4`（不做透视除法），导致鼠标射线方向与光标位置无关；改用齐次除法 `MultiplyPoint` 后 Move/Rotate/Scale 全部正常。
- **场景点击拾取错误**：同源反投影问题 + 包围球重叠误选；改为正确反投影 + 局部空间 OBB 射线求交（跳过相机在球内的地面/飘台）。
- **拖动画布物体被动画预览回弹**：拖拽时自动暂停预览并重建 Undo 基准；恢复时间轴交互时同步刷新基准避免误记 Undo。
- 自动化验证：`--gizmo-test` 16 项检查连续两次全部 PASS；`--selftest` 保持 PASS。

v0.12 Animation / Shader Graph 不再自动最大化 + 关闭面板按"上次位置"重开（`--dock-test` 扩至 44 项，`--ui-test` 250 项，七套回归全部 PASS）：
- **不再占满编辑器**：移除 `OpenShaderGraph` 与 Project 面板双击动画剪辑中的自动 `Dock.Maximize(...)`；Animation / Shader Graph 现在和其他面板一样在自己所在的停靠区域打开并激活（同时保留标签双击 / 右键菜单的手动 `Maximize`）。`OpenShaderGraph` 仅 `OpenPanel + Activate`，双击动画仅 `OpenPanel + Activate`。
- **上次位置记忆**（`DockLayout.cs`）：`ClosePanel` 前调用 `RememberPlace` 记录面板位置：浮动窗口记录矩形；共享标签组记录兄弟标签与插入索引；独立叶子记录父分割方向/比例/左右上下侧以及兄弟子树的全部标签。`OpenPanel` 在面板未打开时优先 `TryRestorePlace`：浮动 → 按原矩形重建浮窗（clamp 到当前停靠区）；共享标签 → 找到包含原兄弟标签的标签组按原索引插回；独立叶子 → 用 `FindRegionNode` 在当前树里找到包含原兄弟区域标签的最小子树，按原方向/比例/侧重新包裹出分割（没有历史位置时走默认：Animation 回到 project/console 旁独立叶子，Shader Graph 首次打开加入右下角标签组）。记忆以 `lastPlace` 写入 `DockManager.Save()` / 从 `Load()` 恢复（随 `EditorLayout.json` 持久化），`ResetDefault` 清空。修复恢复分屏时先改 `region.Parent` 再读父节点导致自环的 bug（先保存 parent / regionWasA 再重组）。
- **测试**：`--dock-test` 新增 8 项（Shader Graph 打开时停靠不最大化且只占所在区域、关闭 Animation 后重开恢复右侧独立叶子分屏（347×214）、拖入 Inspector 标签组关闭后重开回到 Inspector 标签组并激活、关闭浮动 Console 后重开恢复浮窗矩形、`lastPlace` 经 Save/Load 往返仍可恢复）；原最大化 Animation / Shader Graph 拖出浮动测试改为显式 `Dock.Maximize` 后执行。`--ui-test` 更新 4 处开面板断言（创建图 / 双击 .shadergraph / 双击动画剪辑 / 双击骨骼剪辑均断言 `Dock.Maximized == null` 且内容矩形小于停靠区），需要大画布做节点几何交互的阶段显式 `Dock.Maximize("shadergraph")` 并新增 phase 177 等待布局稳定后继续；共 250 项全部 PASS。新增 `--demo-ui 17`（双击剪辑后的停靠 Animation 面板）与 `Screenshots/animation_docked.png`、`--demo-ui 18` 与 `Screenshots/shadergraph_docked.png`。

v0.11 停靠面板自由浮动（`--dock-test` 扩至 36 项，七套回归全部 PASS）：
- **问题**：停靠区铺满整个窗口，拖拽标签时指针几乎总在某个停靠面板上，松手必被吸附回停靠状态；且打开 Animation / Shader Graph 编辑器会自动 `Maximize`，而最大化分支既不允许从标签起拖（`else if (!maximized)`）也在绘制后直接 `return` 跳过 `UpdateTabDrag`，导致这两个面板完全无法拖出。
- **修复**：
  - 拖出浮动（tear-off）：拖动标签时不再把"自身面板"当作停靠目标（不显示罗盘）；松手时若没有有效停靠目标，且指针不在源标签栏内（小幅误触取消），就把面板脱离主停靠树成为浮动窗口——拖到自身面板内容区、工具栏/状态栏/停靠区外、或已有浮动窗口上都可浮动；拖到其他停靠面板仍按 VS 五向罗盘停靠/分屏。幽灵标题栏在不吸附时显示绿色 `Float` 徽标与 "Release to float" 提示（`DockManager.DragWouldFloat`）。浮动窗口尺寸随源面板区域缩放（`DefaultFloatRect`，420×280 起，不超过停靠区）。
  - 最大化面板可拖出：`Draw` 最大化分支也会调用 `UpdateTabDrag`，最大化时同样允许在标签上起拖（双击仍切换最大化）；拖动超过阈值即 `_maximized = null` 还原布局并开始拖动，可再停靠或浮动。
  - 标签右键菜单（`OpenTabMenu`，停靠/浮动标签与浮动标题栏空白处均可）：`Float` / `Dock`、`Maximize` / `Restore`、`Close`（Popup id `dock-tab-menu`，项 id `dockmenu/float|dock|max|close`，`DockManager.TryGetTabMenuItemRect` 供测试）。新增公共 `DockManager.FloatPanel(tab, at)` / `DockFloat(tab)`；`DockFloatBack` 与 `TryGetPanelContentRect` 支持浮动面板继续渲染 Scene/Game/Shader Graph/Animation 内容；`GetTabRect` 支持最大化状态。浮动窗口标题栏新增停靠按钮（`×` 左侧）；拖到自身/其他浮动窗口上方或空白处保持浮动（不会被浮窗下方被遮挡的停靠面板吸附）。
- **测试**：`--dock-test` 由原有检查扩至 36 项（原"自身中央松手无操作"改为"拖到自身内容区撕离为浮动窗口且同组其他标签留在停靠树"；新增最大化 Animation 标签拖出浮动、浮动标签右键 Dock 菜单停靠回主区、最大化 Shader Graph 的右键 Float 菜单浮动、浮动 Shader Graph 标题栏拖到 Scene 面板停靠回主区）；新增 `--dock-test` 所需的右键盘点击与弹出菜单点击步骤。七套回归全部 PASS。

v0.10 glTF 2.0 骨骼蒙皮模型 + 动画导入、GPU 蒙皮与机器人示例资产（`--ui-test` 扩至 250 项，七套回归全部 PASS）：
- **真实动画导入**：新增 glTF 2.0 导入器（`.glb` 二进制容器 / `.gltf` JSON，见资产管线一节）。RobotExpressive.glb（来源 three.js examples，CC0 1.0，作者 Tomás Laulhé / 修改 Don McCurdy；`Assets/Models/RobotExpressive/` 附 README 许可说明）作为项目资产：14 个网格部件合并为 7214 顶点的蒙皮网格（3 个材质子网格：Grey / Main / Black，材质因子转换为嵌入 PBR 材质），74 节点骨架与 57 槽蒙皮调色板，14 个动画（`Dance / Death / Idle / Jump / No / Punch / Running / Sitting / Standing / ThumbsUp / Walking / WalkJump / Wave / Yes`）抽取为 `Assets/Models/RobotExpressive/Animations/*.anim` 骨骼剪辑（确定性 GUID、`generatedBy` 元数据），24fps 原始线性关键帧；模型获得 GPU 渲染缩略图。
- **GPU 线性混合蒙皮**：`Vertex` 扩展为 80 字节（+`Joints`/`Weights`），`MeshData`/`.mesh`/`.model` 产物升级到版本 2；`SkinnedMeshRenderer` 组件（序列化/克隆/场景存取）；`SceneRenderer` 每帧计算关节调色板并上传 `SkinPalette` storage buffer，顶点着色器 4 关节混合并变换位置/法线/切线；`Standard` / `GraphPBR`（group3 b9）与 `Shadow` / `DepthOnly` / `SelectionMask`（group2 b0）全部接入；按材质子网格绘制并共享调色板，支持材质覆盖、阴影、选中描边与多实例。
- **骨骼动画运行时与编辑器**：`SkeletonTrack` / `AnimationClipData.SkeletonTracks`（四元数 Slerp、STEP、CUBICSPLINE）；`SkeletalPose.Apply` + `AnimatorRuntime` 自动区分骨骼剪辑与旧曲线剪辑；`ModelInstance.Instantiate`（根物体 + `SkinnedMeshRenderer` + `Skeleton` 74 骨骼层级 + 自动绑定默认剪辑 `Idle`）、`ResetSkeleton`、`PreferredClipGuid`、`DefaultUniformScale`；`EditorApp.InstantiateModelAsset`、拖放模型到场景即实例化蒙皮模型、`Instantiate in Scene` 按钮；`SkinnedMeshRenderer` Inspector（模型/骨架统计/材质槽/阴影/Tint）、glTF 模型 Inspector（网格统计、骨架、嵌入材质、14 个剪辑 Open 按钮）、骨骼剪辑资产 Inspector（Skeletal 类型/轨数/关键帧数）、动画面板**骨骼剪辑只读时间轴**（轨列表、Dope Sheet 关键帧、位移/缩放/四元数通道曲线、可擦洗并实时驱动机器人）；双击 Project 中骨骼剪辑自动绑定场景中的机器人并最大化动画面板；Play 模式由 `AnimationSystem` 推进骨骼剪辑，停止后恢复。
- **示例场景**：`SampleContent.EnsureRobotSample` 首次运行时把 `Robot` 实例（缩放 0.415 → 约 1.85m 高，位于 (4.3, 0.02, 2.4)，面向相机，播放 `Idle`）加入 `SampleScene.scene`；`--hierarchy-test` 在内存中移除机器人以保持原有 30 物体层级基线。
- 测试与截图：`--ui-test` 新增 29 项（模型产物/骨架/调色板/材质、权重归一化与多骨骼混合、14 个 `.anim` 抽取与解析、SampleScene 实例与骨骼路径、缩略图、GPU 蒙皮 0 校验错误、双击骨骼剪辑打开骨骼时间轴、Dance 采样旋转/ Running 位移轨、模型 Inspector + Instantiate、模型重导入 GUID 稳定并继续蒙皮渲染、Idle 切换、Play 模式 Idle 推进、停止恢复），共 250 项全部 PASS；新增截图 `Screenshots/robot_scene.png`（Scene 视图 Dance）、`Screenshots/robot_animation.png`（骨骼动画面板 Running）、`Screenshots/robot_model_inspector.png`（模型 Inspector + 抽取的动画资产），新增 `--demo-ui 13/14/15`。

v0.9 多阶段 Shader Graph、编辑器易用性与 Dock 双击崩溃修复（`--ui-test` 扩至 221 项，七套回归全部 PASS）：
- **多阶段（参考 Godot VisualShader 的分阶段函数）**：`ShaderNode.Stage`（`"fragment"` / `"vertex"`，旧图缺省 fragment，加载时自动补一个空的 Vertex Output）；新增 `Vertex Output`（输入 Position / Normal / UV，全部可选、未连接直通）与顶点输入节点 `Vertex Position / Vertex Normal / Vertex UV`；节点定义带 `AllowVertex/AllowFragment`，顶点阶段节点菜单自动隐藏 fragment-only 节点，跨阶段连线和阶段不支持节点由编译器给出可读错误；`ShaderGraphCompiler` 分别生成 `eval_graph` 与 `eval_vertex` 代码注入 `GraphPBR.wgsl` 的 `//@@GRAPH_CODE@@` / `//@@VERTEX_CODE@@`，`vs_main` 使用生成的 Position/Normal/UV；顶点阶段纹理采样用 `textureSampleLevel(·, 0.0)`，`LMaterial` 绑定可见性扩为 Vertex|Fragment 以便顶点阶段读取属性/贴图；`ShaderGraphData.AddNode/Connect/RemoveNode` 强制同阶段与输出节点不可删除。默认图包含空的 Vertex 阶段；示例 `Rim Glow` 增加 Vertex 阶段呼吸波纹（`Position += Normal * sin(Time * _PulseSpeed) * _WaveAmount`，新增 `_WaveAmount` 属性）。节点库 `MenuDefsFor(stage)` 按阶段过滤。
- **Fragment Output / Vertex Output 说明**：输出节点不是必填参数列表——每个输入都是可选的，未连接的端口使用默认值；节点重命名为 `Fragment Output` / `Vertex Output`，Graph Inspector 选中输出节点时逐项显示输入是否 connected 以及默认值（如 Base Color `0.8 grey`、Alpha `1.0`、Metallic `0.0`、Smoothness `0.5`、Normal `(0,0,1)`、Emission `black (off)`、AO `1.0`）。
- **编辑体验重做**：移除顶部多余的 Add Node / Delete / Frame / Save 按钮，工具栏只保留阶段标签（Fragment / Vertex）、`WGSL` 预览开关与编译状态；右键空白画布弹出**可搜索的添加节点菜单**（自动聚焦搜索框、按标题/类型/分类过滤、按当前阶段列出节点）；画布支持**空白拖拽框选**、**Ctrl/Shift+点击多选**、**多选整体拖动**、右键节点菜单（Copy/Cut/Duplicate/Delete/Frame Selection）与多选侧栏批量操作；快捷键 `Ctrl+C/X/V/D`（复制/剪切/粘贴到光标处/复制副本，剪贴板为节点+内部连线 JSON，粘贴自动切换到来源阶段）、`Ctrl+A`、`Delete/Backspace`、`Ctrl+S`、`F` / `Shift+F`、`Ctrl+Z/Y`；新增 **WGSL 编译代码预览面板**（语法高亮、行号、只读滚动，自动定位到当前阶段的 `fn eval_vertex` / `fn eval_graph`，开关状态实时刷新）；节点标题/端口文字随画布缩放，修复低缩放下文字截断。
- **修复双击动画 / Shader Graph 资产时的 Dock 崩溃**：根因是 Project 面板在 `DockManager.Draw` 枚举 `_leaves` 期间调用 `OpenPanel`（新面板首次打开会 `ComputeLayout` 重建 `_leaves`）或 `Activate`（重排浮动窗口），导致 `Collection was modified` 异常。现在 `Draw` 对 `_leaves` / `Floats` 使用快照迭代，并新增 `DockManager.IsVisibleActive` 与 `Unmaximize`。双击 `.shadergraph` 会打开、激活并最大化 Shader Graph 编辑器；双击动画剪辑会加载剪辑并打开、激活并最大化 Animation 编辑器，均不再抛帧异常。
- 测试与截图：`--ui-test` 新增 37 项（Rim Glow 多阶段材质真实渲染校验、WGSL 代码预览打开/内容/关闭、Fragment↔Vertex 阶段切换、Vertex 阶段节点菜单过滤与节点添加保存、顶点节点连线后的生成代码与 GPU 校验、框选、多选批量按钮、多选整体拖动与自动保存、Ctrl+C/V/X/D/A、Delete、双击 Shader Graph / 动画面板无帧异常且对应编辑器最大化、默认工具栏按钮移除校验），共 221 项全部 PASS；刷新 `Screenshots/shader_graph_editor.png`（含 WGSL 预览）、`Screenshots/shader_graph_material.png`，新增 `Screenshots/shader_graph_vertex.png`，`--demo-ui 10/11/12`。

v0.8 Shader Graph 节点着色器编辑器（`--ui-test` 扩至 184 项，七套回归全部 PASS）：
- **Shader 也是资产**：新增 `.shadergraph` 资产（JSON：`name`/`properties`/`nodes`/`edges`/`nextNodeId`，位于 `Assets/Shaders/`）；`AssetDatabase` 支持 `LoadShaderGraph/SaveShaderGraph/CreateShaderGraph` 与缓存失效、`Imported` 通知；Project 面板为 Shader 绘制节点图图标、双击打开 Shader Graph 编辑器；`Assets ▸ Create Shader Graph` 创建默认 PBR 图；示例资产 `Assets/Shaders/Rim Glow.shadergraph` + 材质 `Assets/Materials/Rim Glow.mat`（MetalPanels 贴图 + 动态青色 Fresnel 边缘光，随工程自动生成）。
- **WGSL 编译**：`ShaderGraphCompiler` 从 Fragment Master 输入反向拓扑求值节点图，生成直线 WGSL 注入 `Engine/Shaders/GraphPBR.wgsl` 的 `//@@GRAPH_CODE@@` 标记（`ShaderLibrary.ExpandText` 展开 `#include`）；端口类型 Float/Vec2/Vec3/Vec4 支持自动提升（Float 广播到向量、Vec4→Vec3 取 rgb、Vec2→Vec3 补 0、Vec3→Vec4 补 1）；Color 属性/常量在编辑器按 sRGB 取色、上传时转线性；错误（缺失属性、非法端口、环路、属性/贴图上限）以可读文本返回并显示在面板与材质 Inspector。
- **节点库**（`ShaderGraphLibrary`，分组 Input / Property / Constant / Math / Vector / Texture）：UV（已应用材质 Tiling/Offset）、Time、World Position、World Normal、View Direction、Object Tint、Fresnel、Property、Float / Vector 2 / Vector 3 / Color 常量、Sample Texture 2D（RGBA/R/G/B/A）、Add/Subtract/Multiply/Divide/Power/Minimum/Maximum/Lerp/Saturate/One Minus/Negate/Absolute/Sine/Cosine/Fraction/Floor、Normalize/Dot Product/Length/Split/Combine；Fragment Master 输入 Base Color / Alpha / Metallic / Smoothness / Normal(TS) / Emission / Ambient Occlusion；支持最多 16 个数值/颜色/向量属性 + 3 个 Texture2D 属性。
- **Shader Graph 编辑器面板**（`PanelsShaderGraph.cs`）：左侧 **Blackboard**（查看/新增/删除暴露属性，选中后在 Graph Inspector 编辑 Name / Display / Type / Default / Range，重命名自动同步节点引用）；中间 **节点画布**（网格背景、按端口类型着色的贝塞尔连线、拖拽节点、从输出端口拖到输入端口连线、点选节点/连线、右键菜单添加/复制/删除节点与删除连线、`Add Node` 分类菜单、MMB 平移、滚轮以光标为中心缩放、`Frame` 适配）；右侧 **Graph Inspector**（节点参数：Property/Texture 下拉、常量数值/颜色、Delete Node；属性设置；连线信息；图概览与 `Create Material Asset`）；顶部工具栏 + 底部状态栏实时显示 `19 nodes · 19 connections · 350 WGSL lines · … · WGSL compiled OK` 或编译错误；编辑后自动保存（`SaveShaderGraph` 触发渲染器失效），保存时做 GPU WGSL 模块 + PBR 管线校验，并并入资产 Undo/Redo（`UndoKind.ShaderGraph`）；布局恢复会重新加载当前编辑图。
- **材质与渲染**：Material Inspector 的 Shader 下拉改为 `Standard` + 项目内全部 Shader Graph；选中图后显示 `Open Shader Graph`、编译错误与 **Exposed Properties**（Color / Float 滑条+数值框 / Vector2 / Texture2D 贴图槽）及 Tiling/Offset，属性覆写保存为 `.mat` 的 `graphProps` / `graphTextures`（Standard ↔ 图切换保留覆写值）。`SceneRenderer` 为每个图编译 1 个 WGSL 模块 + 4 条 PBR 管线（Opaque/Transparent × 单/双面）；材质 UBO 扩至 512 字节（前 80 字节复用标准材质头，`custom[16]` 位于偏移 80），3 个贴图槽绑定图的 Texture2D 属性（采样器取首个已指派贴图的导入设置）；图编译失败安全回退 Standard 且不产生未捕获 WebGPU 校验错误；保存/撤销即释放旧管线与材质缓存并热重载。
- 测试与截图：`--ui-test` 新增 48 项 Shader Graph 端到端检查（创建图/默认节点与属性、面板停靠最大化、GPU 编译校验、Add Node 菜单与常量节点、拖拽节点、端口拖线连接、节点参数拖拽与自动保存、删除节点、Blackboard 增删改属性、Shader Inspector 创建材质、材质暴露属性编辑与 `graphProps` 落盘、图材质真实渲染与管线编译、Shader 下拉 Standard ↔ 图往返、编译错误上报与回退、修复后重编译、Undo/Redo 还原图资产、Rim Glow 示例 GPU 校验、全程 0 校验错误），共 184 项全部 PASS；新增 `Screenshots/shader_graph_editor.png` 与 `Screenshots/shader_graph_material.png`，新增 `--demo-ui 10/11`。

v0.7 资产管线与 Unity 风格材质编辑器（`--ui-test` 扩至 136 项，七套回归全部 PASS）：
- **导入缓存与按后端压缩（类似 Unity 平台设置）**：`.meta` 增加 `settings` 导入设置节点；`Library/ImportCache.json` 的缓存键 = 源文件 mtime/size + 导入器版本 + **图形后端压缩配置**（`vulkan+bc` 等）+ 设置哈希，切换后端或改设置即自动重导入。WebGPU 设备创建时请求 `texture-compression-bc` 特性；贴图导入器解码 PNG → MaxSize 降采样 → Mip 链 → 自动选格式（法线 BC5、含 alpha 的颜色 BC3、不透明颜色/线性数据 BC1、UI/关闭/RGBA 回退；BC 纹理保持 4x4 块对齐并省略块对齐以外的尾 Mip）→ 纯 C# BC1/BC3/BC4/BC5 块编码 → `Library/Artifacts/<guid>.tex` 二进制产物（含各 Mip）；渲染器直接上传压缩块与 Mip（`QueueWriteTexture` 按块行距）并按贴图导入设置选择采样器（Wrap × Filter × Aniso）。新增 `Screenshots/texture_import_settings.png`。
- **材质编辑器按 Unity Standard 重做**：Shader / Rendering Mode / Double Sided / Main Maps（Albedo 颜色+缩略图贴图槽、Metallic/Smoothness 滑条+数值框、Normal Map+Scale、Occlusion(ORM)+Strength、Emission 开关+颜色+强度、Tiling/Offset）；`MaterialData` 新增 `renderingMode`（旧材质缺省按 alpha 推断），渲染器支持 Opaque / Cutout（alpha 阈值 discard）/ Transparent（混合）与 Double Sided（Cull=None 管线 + 片元 `front_facing` 翻转法线）；贴图槽下拉改为带缩略图的纹理列表（`Screenshots/material_editor.png`）。
- **Texture / Model / AnimationClip 导入设置 Inspector**：显示导入统计（源尺寸/产物描述/负载大小/后端配置；顶点/三角形/包围盒；时长/关键帧/采样率等）与可编辑设置（纹理类型/压缩/最大尺寸/Mip/Wrap/Filter/Aniso；模型 Scale/Normals/Tangents；动画 Loop/Resample Curves + Sample Rate + Apply/Open），修改后实时重导入、重建 `.tex`/`.mesh` 产物与缩略图、失效并重建 GPU 缓存；新增 `--demo-ui 7/8/9` 与 `Screenshots/model_import_settings.png`。
- **修复修改贴图导入设置后缩略图变黑/品红且无法恢复**：重导入时 Inspector（先绘制）让旧缩略图失效，同一帧稍后绘制的 Project 面板随即用新 PNG 重建了缩略图并重新绑定了 UI 纹理槽；帧末的延迟清理却仍按"旧槽位"把**新**绑定组释放掉，导致此后该槽一直无绑定（Project 面板显示品红/未初始化采样、Inspector 显示黑块），且缓存的缩略图 id 不再触发重建，切换类型也回不来。现在 `UIRenderer` 为每个纹理槽维护递增 `Generation`，延迟清理只在槽位仍停留在旧代时调用 `ForgetTexture(key, generation)`（已被同帧重建的槽保持不动），旧 GPU 纹理在帧末 UI 渲染后单独释放；同时修复了重导入时 UI 缩略图资源被立即销毁导致的 WebGPU 校验错误。
- **缩略图与 Inspector 预览随导入格式变化**：此前缩略图直接用源 PNG 生成、与最终导入产物无关，所以切换 Texture Type / Compression 后缩略图"还是以前那个"。现在 `TexturePacking.cs` 新增软件 `BcDecoder`（BC1 四色/三色块、BC3 调色板+插值 alpha、BC4 8 值/6+0-255 单通道、BC5 双通道重建 Z），`ImportTexture` 改为解码导入产物 `.tex` 的 Mip 0（BC1/BC3/BC4/BC5 或 RGBA8）生成缩略图 PNG，因此缩略图与 Inspector 预览真实反映导入格式：切到 Normal Map 后显示 BC5 蓝紫色法线图、BC4 显示灰度图、RGBA8/BC1/BC3 显示对应量化结果；纹理导入缓存键升级为 `p2` 让旧缓存自动重建缩略图；Inspector 预览标题改为 `Decoded from the imported texture: <格式> · <Filter> · <Wrap>`（`Screenshots/texture_import_settings.png` 已刷新）。
- 顺带：新版 `--ui-test` 资产回归覆盖 43 项检查（产物格式/缓存键/后端配置、改压缩→RGBA8→Automatic→BC5→MaxSize→Mip→Filter→Reset、每次重导入后缩略图纹理槽仍有效、BC5 法线缩略图偏蓝 / Reset 后恢复 BC1 颜色缩略图、模型缩放/法线重导入、动画 24fps 重采样、材质 Cutout+DoubleSided 落盘与渲染、全程 0 条 WebGPU 校验错误），测试开始前将 Bricks 纹理导入设置重置为默认值以保证基线与项目状态无关，测试结束恢复 `.meta`/`.anim`/`.mat` 与产物。

v0.6.1 编辑器样式设置（`--ui-test` 扩至 93 项，七套回归全部 PASS）：
- **新增 Editor Style / Preferences 设置窗口**（工具栏齿轮 `Edit ▸ Preferences…` / `Ctrl+,`）：可编辑 **UI 字体大小（10–16 px）**、**强调色**（8 个预设 + 专业拾色器）、**选中高亮色**（拾色器），带实时控件预览与 `Reset to Defaults`；修改实时应用到整个编辑器（`Gui.TextScale` 全局文字缩放 + `Theme.ApplyStyle` 调色板），自动持久化到 `Library/EditorSettings.json`。
- UI 库新增 `Gui.Slider`；`Gui` 所有文字测量/绘制统一走 `Gui.ResolveSize` 以支持全局字号缩放（字形按新像素尺寸按需栅格化）。
- 选中色统一走主题：Hierarchy 多选行、Project 资产格、资产下拉当前行、动画 Dope Sheet 属性行不再硬编码蓝色。
- 新增截图 `Screenshots/editor_style.png`（默认样式）与 `editor_style_large.png`（16px + 橙色强调色），`--demo-ui 6` 视觉演示。

v0.6 编辑器体验修复（`--ui-test` 69 项 + 原有六套回归全部 PASS）：
- **Gizmo 不再溢出到其它面板**：根因是 `Gui.PopClip()` 在嵌套裁剪（Gizmo 的视口裁剪 + 文字标签裁剪）时把裁剪栈弹错一层、恢复成了全屏裁剪；修正后 Gizmo 手柄与坐标轴指示器严格裁剪在 Scene 视口内（见 `Screenshots/editor_scene.png`）。同一修复也顺带修正了所有嵌套裁剪（滚动视图内文字、动画曲线区等）。
- **Play 模式正确切换与还原**：点击 Play 自动打开/切到 **Game 面板**（即使面板此前被关闭）；进入时对场景做真实序列化快照，停止时恢复场景对象、选中对象、动画预览（clip/时间轴）并切回 Play 前的标签页（Scene）。
- **停用 Mesh Filter 生效**：`SceneRenderer` 收集绘制项、Scene 拾取、Gizmo 包围盒与 `F` 聚焦均尊重 `MeshFilter.Enabled`。
- **工具栏整理**：移除右上角重复的 `Layout` 与 `Play` 按钮；`Layers` 变为可用的场景可见性下拉菜单（逐层眼睛开关 + `Show All`，隐藏层在 Scene 视图不渲染且不可拾取，状态随布局持久化）。
- **Tag / Layer 编辑**：Inspector 对象头下方可下拉修改 Tag / Layer（进入 Undo），并支持 `Add Tag...` / `Add Layer...` 新建并持久化到 `ProjectSettings.json`。
- **专业拾色器**：修复"点击颜色块弹窗瞬间关闭"（打开弹窗后 `Pressed` 被弹窗拦截导致未消费点击）的根因，并重写为 SV 方块 + 色相条 + Alpha 条 + 预览 + Hex + RGBA 通道 + 预设的完整拾色器（见 `Screenshots/color_picker.png`）。
- **Inspector 对齐 Unity**：组件标题栏整行可折叠/展开、Transform（含多选检查器）可折叠；资产下拉列表改为缩略图（材质/模型/贴图 GPU 缩略图，回退为类型图标，见 `Screenshots/asset_picker_thumbnails.png`）；资产下拉/菜单弹窗接近窗口底部时自动向上翻转。
- 顺带修复：Animation 面板在未加载剪辑时会把默认下拉项误当成"用户选择"，导致选中任意对象就被自动挂上 Animator 的问题（现只在用户显式选择剪辑时加载）。
- 新增 `--ui-test` 回归与 `--demo-ui 0..5` 演示模式、`Screenshots/color_picker.png` / `asset_picker_thumbnails.png` / `layers_menu.png`，并刷新 `editor_scene.png` / `editor_play.png`。

后续演进建议：点光源立方体阴影与局部阴影图集合并 → TAA + 运动矢量 → 蒙皮动画 + 状态机编辑器 → Prefab 与场景多选 → SSR/SSAO 质量提升 → glTF/FBX 导入。
