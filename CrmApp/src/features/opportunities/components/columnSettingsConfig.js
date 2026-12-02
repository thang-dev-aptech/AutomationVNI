export const DEFAULT_COLUMNS = {
  title: true,
  customer: true,
  phone: true,
  source: true,
  assignee: true,
  watchers: true,
  stage: true,
  value: true,
  lastActivity: true,
  actions: true,
}

export const COLUMN_DEFINITIONS = [
  { key: 'title', label: 'Tên cơ hội', fixed: true },
  { key: 'customer', label: 'Khách hàng' },
  { key: 'phone', label: 'Số điện thoại' },
  { key: 'source', label: 'Kênh nguồn' },
  { key: 'assignee', label: 'Phụ trách' },
  { key: 'watchers', label: 'Người theo dõi' },
  { key: 'stage', label: 'Giai đoạn' },
  { key: 'value', label: 'Giá trị' },
  { key: 'lastActivity', label: 'Hoạt động cuối' },
  { key: 'actions', label: 'Hành động', fixed: true },
]

export const getStoredColumns = () => {
  try {
    const raw = localStorage.getItem('crm_opp_columns')
    if (raw) {
      return { ...DEFAULT_COLUMNS, ...JSON.parse(raw) }
    }
  } catch {
    // ignore exceptions in sandbox/private mode
  }
  return DEFAULT_COLUMNS
}

export const setStoredColumns = (cols) => {
  try {
    localStorage.setItem('crm_opp_columns', JSON.stringify(cols))
  } catch {
    // ignore
  }
}
