# 原生液态玻璃

`GlassPanel` 是 WPF 装饰器。它通过 `VisualBrush` 取样同一个窗口里的下层原生视觉树，用 Direct3D 像素着色器折射画面。文本、图标和交互控件由 WPF 单独绘制。玻璃的背部取样范围会随布局和渲染位移更新，静止时暂停刷新。

`Source` 指向实际位于玻璃后面的 WPF 元素，前景控件放在 `Child`。背景和玻璃作为同一 `PresentationSource` 下的独立图层。

```csharp
var glass = new GlassPanel
{
    Source = backgroundLayer,
    Clarity = 0.74,
    Radius = 24,
    Child = toolbar
};
```

`Clarity` 从 0 到 1，值越大，玻璃越清透，边缘折射越明显。圆角按短边裁剪，胶囊使用圆端，其余圆角使用连续曲率。鼠标位置会轻微改变高光方向，系统关闭客户端动画时使用稳定光源。DX9 像素着色器 3.0 运行在 GPU，软件渲染使用简化的 2.0 着色器和真实取样位移。滑块按下时会弹性放大，取样并放大轨道，跟随拖动速度拉伸，松手后恢复白色胶囊。交互参考 [WWDC25 滑杆演示](https://developer.apple.com/videos/play/wwdc2025/284/?time=1063)。

着色器的圆角距离场、凹弯月面、Snell 折射、色散及菲涅耳高光根据 [Oliver Nemo 的 webgl-apple-liquid-glass](https://github.com/Oliverrr2424/webgl-apple-liquid-glass/blob/e8030bd0732bc91652e44b85f84e2ed7aa498679/src/shaders.js) 移植为 HLSL。保留了 [MIT 许可](LICENSE.webgl-apple-liquid-glass)。材质的使用场景和交互参考 [Apple WWDC25 Meet Liquid Glass](https://developer.apple.com/videos/play/wwdc2025/219/) 及 [Apple 界面指南](https://developer.apple.com/design/human-interface-guidelines/materials)。

普通编译使用随项目附带的着色器字节码。修改 HLSL 后，在 Windows 运行 `./native/Glass/Shaders/Build.ps1`，由系统的 `d3dcompiler_47.dll` 生成 `.ps` 文件。

要检查 GPU 材质，请截取已显示的原生窗口。WPF 的 `RenderTargetBitmap` 使用软件渲染。离屏检查可在创建窗口前将 `RenderOptions.ProcessRenderMode` 设为 `SoftwareOnly`，从而选用软件折射着色器。

弹出菜单通过 `MenuGlass` 将阅读区映射到弹窗坐标，使用与工具栏相同的玻璃材质。菜单分组、图标和文字层级参考 [Apple 菜单设计指南](https://developer.apple.com/design/human-interface-guidelines/menus)及 [Mac 预览使用手册](https://support.apple.com/zh-hans/guide/preview/prvw846b61d3/mac)。
