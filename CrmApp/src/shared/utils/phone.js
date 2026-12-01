export function formatVnPhone(value) {
  if (typeof value !== 'string' || !value.startsWith('+84')) return value
  const local = `0${value.slice(3).replace(/\D/g, '')}`
  if (local.length !== 10) return value
  return `${local.slice(0, 4)} ${local.slice(4, 7)} ${local.slice(7)}`
}
