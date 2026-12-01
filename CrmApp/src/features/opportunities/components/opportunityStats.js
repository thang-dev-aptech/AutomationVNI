export const formatCurrencyVnd = (amount) => {
  if (amount == null || isNaN(amount)) return '0 ₫'
  try {
    return new Intl.NumberFormat('vi-VN', {
      style: 'currency',
      currency: 'VND',
      maximumFractionDigits: 0,
    }).format(amount)
  } catch {
    return `${Number(amount).toLocaleString('vi-VN')} ₫`
  }
}
