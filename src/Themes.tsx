import {
  Button as FluentButton,
  Card,
  FluentProvider,
  Switch,
  webLightTheme,
} from '@fluentui/react-components'
import { FadeSnappy, ScaleSnappy } from '@fluentui/react-motion-components-preview'
import LiquidGlass from 'liquid-glass-react'
import {
  createContext,
  useContext,
  useLayoutEffect,
  useRef,
  type ButtonHTMLAttributes,
  type CSSProperties,
  type HTMLAttributes,
  type InputHTMLAttributes,
  type ReactNode,
} from 'react'
import './themes.css'

export type Theme = 'liquid' | 'windows' | 'minimal'

const ThemeContext = createContext<Theme>('minimal')

interface ThemeEffectsProps {
  theme: Theme
  transparency: number
  children: ReactNode
}

export function ThemeEffects({ theme, transparency, children }: ThemeEffectsProps) {
  const clarity = Math.max(0, Math.min(1, transparency / 100))
  const style = { '--theme-transparency': clarity } as CSSProperties

  return (
    <ThemeContext.Provider value={theme}>
      <FluentProvider className="theme-root" data-theme={theme} theme={webLightTheme} style={style}>
        {children}
      </FluentProvider>
    </ThemeContext.Provider>
  )
}

type SurfaceVariant = 'panel' | 'bar' | 'menu'

interface SurfaceProps extends HTMLAttributes<HTMLElement> {
  as?: 'div' | 'header' | 'footer' | 'section' | 'aside' | 'main' | 'nav'
  variant?: SurfaceVariant
}

const lensProfiles = {
  panel: { cornerRadius: 22, displacementScale: 42, aberrationIntensity: 1.6 },
  bar: { cornerRadius: 28, displacementScale: 64, aberrationIntensity: 2.1 },
  menu: { cornerRadius: 18, displacementScale: 53, aberrationIntensity: 1.8 },
} satisfies Record<
  SurfaceVariant,
  {
    cornerRadius: number
    displacementScale: number
    aberrationIntensity: number
  }
>

const lensPosition: CSSProperties = {
  position: 'absolute',
  top: '50%',
  left: '50%',
  width: '100%',
  height: '100%',
}
const origin = { x: 0, y: 0 }

function GlassLens({ variant }: { variant: SurfaceVariant }) {
  const lens = useRef<HTMLDivElement>(null)

  useLayoutEffect(() => {
    const layer = lens.current
    const filterId = layer?.querySelector('svg filter')?.id

    if (layer && filterId) {
      // Sample the scene from the surface's outer layer in Chromium.
      layer.style.setProperty('--theme-refraction', `url("#${filterId}")`)
    }
  }, [])

  return (
    <div className="theme-glass-lens" ref={lens} aria-hidden="true">
      <LiquidGlass
        className="theme-glass-component"
        {...lensProfiles[variant]}
        mode="standard"
        padding="0"
        style={lensPosition}
        elasticity={0}
        globalMousePos={origin}
        mouseOffset={origin}
      >
        {null}
      </LiquidGlass>
    </div>
  )
}

export function Surface({
  as: Element = 'div',
  variant = 'panel',
  className = '',
  children,
  ...props
}: SurfaceProps) {
  const theme = useContext(ThemeContext)
  const surfaceProps = {
    ...props,
    className: `theme-surface ${className}`,
    'data-theme-surface': theme,
    'data-variant': variant,
  }

  if (theme === 'windows') {
    const surface =
      Element === 'div' && variant !== 'bar' ? (
        <Card appearance="filled" {...surfaceProps}>
          {children}
        </Card>
      ) : (
        <Element {...surfaceProps}>{children}</Element>
      )

    if (variant === 'menu') {
      return (
        <ScaleSnappy visible appear outScale={0.96} animateOpacity>
          {surface}
        </ScaleSnappy>
      )
    }

    if (variant === 'panel') {
      return (
        <FadeSnappy visible appear>
          {surface}
        </FadeSnappy>
      )
    }

    return surface
  }

  return (
    <Element {...surfaceProps}>
      {theme === 'liquid' && <GlassLens variant={variant} />}
      {children}
    </Element>
  )
}

interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  appearance?: 'primary' | 'secondary' | 'subtle'
  icon?: ReactNode
}

export function Button({
  appearance = 'subtle',
  icon,
  type = 'button',
  className = '',
  children,
  ...props
}: ButtonProps) {
  const theme = useContext(ThemeContext)
  const buttonClassName = `theme-button ${className}`

  if (theme === 'windows') {
    return (
      <FluentButton
        appearance={appearance}
        icon={icon != null ? <>{icon}</> : undefined}
        type={type}
        className={buttonClassName}
        {...props}
      >
        {children}
      </FluentButton>
    )
  }

  return (
    <button type={type} className={buttonClassName} data-appearance={appearance} {...props}>
      {icon && (
        <span className="theme-button-icon" aria-hidden="true">
          {icon}
        </span>
      )}
      {children}
    </button>
  )
}

interface ToggleProps
  extends Pick<InputHTMLAttributes<HTMLInputElement>, 'checked' | 'disabled' | 'onChange'> {
  label: string
  className?: string
}

export function Toggle({ label, className, ...props }: ToggleProps) {
  const theme = useContext(ThemeContext)

  if (theme === 'windows') {
    return <Switch label={label} labelPosition="before" className={className} {...props} />
  }

  return (
    <label className={className}>
      {label}
      <input type="checkbox" {...props} />
    </label>
  )
}
