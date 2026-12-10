import type { ReactNode } from 'react'

/**
 * One row of a settings card outside the coordinator settings form: label and description on the left, the control
 * on the right, or below when stacked.
 */
export function SettingLine({ label, description, hint, stacked, changed, children }: {
  label: ReactNode
  description?: ReactNode
  hint?: ReactNode
  stacked?: boolean
  changed?: boolean
  children?: ReactNode
}) {
  return (
    <div className={`setting-row${stacked ? ' is-stacked' : ''}${changed ? ' is-changed' : ''}`}>
      <div className="setting-text">
        <div className="setting-label"><span>{label}</span></div>
        {description && <div className="setting-description">{description}</div>}
      </div>
      {children && (
        <div className="setting-control">
          {children}
          {hint && <div className="setting-hint">{hint}</div>}
        </div>
      )}
    </div>
  )
}
