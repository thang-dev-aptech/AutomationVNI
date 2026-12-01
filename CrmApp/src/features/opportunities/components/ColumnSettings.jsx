import React, { useState, useEffect, useRef } from 'react'
import { Icon } from '../../../shared/components/Icon'
import {
  COLUMN_DEFINITIONS,
  DEFAULT_COLUMNS,
  setStoredColumns,
} from './columnSettingsConfig'

export const ColumnSettings = ({ columns = DEFAULT_COLUMNS, onChange }) => {
  const [open, setOpen] = useState(false)
  const menuRef = useRef(null)

  useEffect(() => {
    const handleClickOutside = (e) => {
      if (menuRef.current && !menuRef.current.contains(e.target)) {
        setOpen(false)
      }
    }
    if (open) {
      document.addEventListener('mousedown', handleClickOutside)
    }
    return () => {
      document.removeEventListener('mousedown', handleClickOutside)
    }
  }, [open])

  const handleToggle = (key) => {
    const next = { ...columns, [key]: !columns[key] }
    setStoredColumns(next)
    onChange?.(next)
  }

  const handleReset = () => {
    setStoredColumns(DEFAULT_COLUMNS)
    onChange?.(DEFAULT_COLUMNS)
  }

  return (
    <div className="crm-opp-col-settings-wrap" ref={menuRef}>
      <button
        type="button"
        className="crm-opp-btn crm-opp-btn--secondary"
        data-testid="btn-column-settings"
        aria-label="Hiển thị cột"
        onClick={() => setOpen(!open)}
        aria-haspopup="true"
        aria-expanded={open}
      >
        <Icon name="settings" size={16} />
        <span className="crm-opp-col-settings-label">Hiển thị cột</span>
      </button>

      {open && (
        <div className="crm-opp-col-dropdown" data-testid="col-settings-dropdown">
          <div className="crm-opp-col-dropdown-header">
            <strong>Hiển thị cột</strong>
            <button
              type="button"
              className="crm-opp-btn-link"
              onClick={handleReset}
              data-testid="btn-reset-columns"
            >
              Mặc định
            </button>
          </div>
          <div className="crm-opp-col-list">
            {COLUMN_DEFINITIONS.map((col) => (
              <label
                key={col.key}
                className={`crm-opp-col-item ${col.fixed ? 'crm-opp-col-item--disabled' : ''}`}
              >
                <input
                  type="checkbox"
                  checked={columns[col.key] !== false}
                  disabled={col.fixed}
                  onChange={() => handleToggle(col.key)}
                  data-testid={`col-toggle-${col.key}`}
                />
                <span>{col.label}</span>
              </label>
            ))}
          </div>
        </div>
      )}
    </div>
  )
}

export default ColumnSettings
