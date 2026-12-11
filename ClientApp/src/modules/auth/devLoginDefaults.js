// Màn đăng nhập luôn để trống. Khi chạy dev có thể tự điền sẵn tài khoản của mình qua
// VITE_DEV_LOGIN_EMAIL / VITE_DEV_LOGIN_PASSWORD trong .env.local; bản production bỏ qua hai biến này.
export function getDevLoginDefaults(env = import.meta.env) {
  if (!env.DEV) return { email: '', password: '' }
  return { email: env.VITE_DEV_LOGIN_EMAIL || '', password: env.VITE_DEV_LOGIN_PASSWORD || '' }
}
