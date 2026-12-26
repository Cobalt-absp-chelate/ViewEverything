# 主题实现

## 液态玻璃

采用 Max Rovensky 的 [liquid-glass-react](https://github.com/rdev/liquid-glass-react) 1.1.1，许可证为 MIT。它在 Chromium 的背景采样层上使用 SVG 位移贴图处理折射和边缘色散，并在独立层保留清晰文字。项目也考察了 [Schwarzerbaum 的扩展实现](https://github.com/Schwarzerbaum/liquid-glass-react) 和 [El Gladiador 的 WebGL2 实现](https://github.com/el-gladiador/liquid-glass-react)。WebView2 使用 Chromium，主项目发布了 npm 包，且支持直接折射背后的页面内容。

WebView2 通过组件生成的滤镜采样外层背后的页面像素。透明度滑杆的值越高，玻璃底色越浅，雾化越低。设置只作用于玻璃外观层。折射强度按面板、工具条和弹出层的尺寸调校。折射取决于玻璃背后可见的页面内容，在带有边缘、图案或色彩变化的区域更清楚。

## Windows

直接使用 Microsoft 开源的 [Fluent UI React v9](https://github.com/microsoft/fluentui) 作为组件库。浅色 Fluent 主题提供颜色和边框令牌，按钮、卡片和开关使用原库组件。弹出层和面板使用官方 [Fluent Motion Components](https://www.npmjs.com/package/@fluentui/react-motion-components-preview) 的 ScaleSnappy 和 FadeSnappy。动画预制组件固定在 0.15.11。

各依赖的许可证随 Web 资源构建，源文件位于 [public/third-party-licenses](public/third-party-licenses)。
