'use strict'
// Ba mục làm việc với file của trang quản lý: xuất hội thoại, nhập và xuất khách, sao lưu.
;(() => {
  const T = globalThis.ZaloTables
  const SHEET = { 'qua-lon': 'File lớn hơn 2 MB. Hãy tách thành nhiều file.', 'qua-nhieu-dong': 'File có hơn 1.000 dòng. Hãy tách thành nhiều file.', trong: 'File không có dữ liệu.', 'khong-doc-duoc': 'Không đọc được file này. Hãy lưu lại dạng .xlsx hoặc .csv.' }
  const SKIPPED = { 'so-sai': 'số điện thoại sai hoặc trống', 'so-lap': 'số đã có ở dòng trên', 'ten-dai': 'tên dài quá 200 chữ', 'ngay-sinh-sai': 'ngày sinh sai', 'the-dai': 'tên thẻ dài quá 100 chữ' }
  const BACKUP = { 'bad-file': 'File này không phải bản sao lưu của tiện ích, hoặc có dòng bị hỏng.', 'bad-version': 'Bản sao lưu này do phiên bản khác của tiện ích tạo ra. Hãy cập nhật tiện ích.', 'bad-hash': 'Bản sao lưu bị hỏng hoặc đã bị sửa.', 'other-account': 'Bản sao lưu này của tài khoản Zalo khác.', 'too-big': 'Dữ liệu lớn hơn 300 MB nên không sao lưu được.', 'account-changed': 'Tài khoản Zalo vừa đổi nên đã dừng. Dữ liệu trên máy không đổi.', busy: 'Danh sách chat ẩn đang thay đổi. Hãy thử lại sau ít giây; dữ liệu trên máy không đổi.' }
  const COLUMNS = [['name', 'Tên'], ['phone', 'Số điện thoại'], ['tags', 'Thẻ'], ['note', 'Ghi chú'], ['birthday', 'Ngày sinh']]
  const DAY = 86400000

  globalThis.ZaloManageFiles = ({ view, node, button, field, card, save, call, ask, gather, toast, refuse, dayOf, state, restart }) => {
    const csv = (rows, name) => save(new Blob([T.toCsv(rows)], { type: 'text/csv;charset=utf-8' }), `${name}-${dayOf(Date.now()).replaceAll('-', '')}.csv`)
    const told = (error, texts) => Object.assign(refuse(error.code || 'file'), { say: texts[error.code] || texts[error.message] })
    const picker = (parent, label, accept, run) => {
      const input = field(parent, label, 'input', { type: 'file', accept })
      input.addEventListener('change', () => { const [file] = input.files; if (file) run(file) })
      return input
    }
    return {
      async export() {
        const chats = await call('chats.list')
        node('h1', 'Xuất hội thoại', view)
        const box = card()
        if (!chats.length) { node('p', 'Chưa có tin nào được lưu. Tin mới tự lưu khi tab Zalo đang mở.', box); return }
        const row = node('div', null, box, 'fields'), search = field(row, 'Tìm chat', 'input', { type: 'search' }), select = field(row, 'Chat cần xuất', 'select')
        const from = field(row, 'Từ ngày', 'input', { type: 'date', value: dayOf(Date.now() - 30 * DAY) }), to = field(row, 'Đến hết ngày', 'input', { type: 'date', value: dayOf(Date.now()) })
        const fill = () => { const q = T.fold(search.value), kept = select.value; select.replaceChildren(); for (const chat of chats) if (T.fold(chat.name).includes(q)) node('option', `${chat.name}${chat.isGroup ? ' (nhóm)' : ''}, ${chat.messages} tin`, select).value = chat.key; if ([...select.options].some(option => option.value === kept)) select.value = kept }
        search.addEventListener('input', fill); fill()
        node('p', 'File ra dạng CSV, mở được bằng Excel. File chứa nội dung chat: chỉ gửi cho người được phép xem.', box, 'muted')
        button(box, 'Tải file về', async () => {
          const chatKey = select.value, [fromDay, toDay] = [from.value, to.value]
          if (!chatKey) throw Object.assign(refuse('chat'), { say: 'Chưa chọn chat nào.' })
          if (!fromDay || !toDay || fromDay > toDay) throw Object.assign(refuse('day'), { say: 'Ngày bắt đầu phải trước ngày kết thúc.' })
          const rows = await gather(async get => { const all = []; let cursor = null; do { const part = await get('messages.export', { chatKey, fromDay, toDay, cursor }); all.push(...part.rows); cursor = part.next } while (cursor); return all })
          if (!rows.length) return toast('Không có tin nào trong những ngày này.')
          csv(T.messageTable(rows), 'hoi-thoai'); toast(`Đã xuất ${rows.length} tin.`)
        }, 'primary').style.justifySelf = 'start'
      },

      async excel() {
        await call('overview') // chưa bắt đầu hay chưa biết chat ẩn thì báo ngay, không để chọn file rồi mới báo
        node('h1', 'Nhập, xuất Excel', view)
        const out = card('Xuất danh sách khách')
        node('p', 'Gồm tên, số điện thoại, thẻ, ghi chú, ngày sinh. File ra dạng CSV, mở được bằng Excel.', out, 'muted')
        button(out, 'Tải danh sách khách', async () => {
          const rows = await gather(async get => { const all = []; for (let page = 1; ; page++) { const part = await get('customers.export', { page }); all.push(...part.rows); if (!part.more) return all } })
          if (!rows.length) return toast('Chưa có khách nào.')
          csv(T.customerTable(rows), 'khach'); toast(`Đã xuất ${rows.length} khách.`)
        }).style.justifySelf = 'start'

        const box = card('Nhập khách từ file')
        node('p', 'File .xlsx hoặc .csv, dòng đầu là tên cột, tối đa 2 MB và 1.000 khách. Nhiều thẻ trong một ô cách nhau bằng dấu chấm phẩy. Số đã có thì chỉ thêm thẻ, ghi chú và ngày sinh còn thiếu, không đổi tên.', box, 'muted')
        const steps = node('div'); steps.style.cssText = 'display:grid;gap:12px'
        const open = async file => {
          steps.replaceChildren()
          let sheet
          try { if (file.size > 2 * 1024 * 1024) throw new Error('qua-lon'); sheet = await globalThis.ZaloSheet.readSheet(new Uint8Array(await file.arrayBuffer()), file.name) } catch (error) { node('p', SHEET[error.message] || SHEET['khong-doc-duoc'], steps, 'warnbox').setAttribute('role', 'alert'); return }
          const header = sheet.rows[0].cells, guess = T.guessColumns(header), row = node('div', null, steps, 'fields'), chosen = {}
          for (const [name, label] of COLUMNS) {
            const select = chosen[name] = field(row, `Cột ${label.toLowerCase()}`, 'select'); node('option', 'Không có', select).value = '-1'
            header.forEach((cell, index) => { node('option', cell.text.trim() || `Cột ${index + 1}`, select).value = String(index) })
            select.value = String(guess[name]); select.addEventListener('change', () => result.replaceChildren())
          }
          const rowsNow = () => T.importRows(sheet, Object.fromEntries(COLUMNS.map(([name]) => [name, Number(chosen[name].value)])))
          button(steps, 'Xem trước', async () => {
            if (chosen.phone.value === '-1') throw Object.assign(refuse('phone'), { say: 'Hãy chọn cột số điện thoại.' })
            const rows = rowsNow()
            if (!rows.length) throw Object.assign(refuse('empty'), { say: SHEET.trong })
            const { create, update, skipped } = await call('customers.import', { rows, commit: false })
            result.replaceChildren(); node('p', `Sẽ thêm ${create} khách, bổ sung ${update} khách, bỏ ${skipped.length} dòng.`, result)
            const table = node('table', null, node('div', null, result, 'scroll')), top = node('tr', null, node('thead', null, table)), body = node('tbody', null, table)
            for (const [, label] of COLUMNS) node('th', label, top).scope = 'col'
            for (const one of rows.slice(0, 5)) { const line = node('tr', null, body); for (const text of [one.name, one.phone, one.tags.join('; '), one.note, one.birthday === false ? 'Không đọc được' : T.birthdayText(one.birthday)]) node('td', text, line) }
            if (rows.length > 5) node('p', `và ${rows.length - 5} dòng nữa`, result, 'muted')
            for (const { line, reason } of skipped.slice(0, 50)) node('p', `Dòng ${line}: ${SKIPPED[reason] || 'không dùng được'}`, result, 'muted')
            if (skipped.length > 50) node('p', `và ${skipped.length - 50} dòng khác`, result, 'muted')
            if (create + update) button(result, `Ghi ${create + update} khách`, async () => { const saved = await call('customers.import', { rows, commit: true }); steps.replaceChildren(); node('p', `Đã thêm ${saved.create} khách, bổ sung ${saved.update} khách.`, steps).setAttribute('role', 'status') }, 'primary').style.justifySelf = 'start'
          }).style.justifySelf = 'start'
          const result = node('div', null, steps); result.style.cssText = 'display:grid;gap:8px'
        }
        const input = picker(box, 'Chọn file', '.xlsx,.csv', file => { input.value = ''; open(file) })
        box.append(steps)
      },

      async backup() {
        const { backupAgeDays } = await call('overview')
        node('h1', 'Sao lưu', view)
        const make = card('Tải bản sao lưu')
        node('p', backupAgeDays === null ? 'Chưa sao lưu lần nào.' : backupAgeDays ? `Lần sao lưu gần nhất: ${backupAgeDays} ngày trước.` : 'Đã sao lưu hôm nay.', make)
        node('p', 'File chứa số điện thoại và nội dung chat. Hãy cất ở nơi chỉ bạn mở được. Chat đang ẩn không nằm trong file.', make, 'warnbox')
        const gate = async () => {
          const now = await globalThis.chrome.runtime.sendMessage({ type: 'get-state' }).catch(() => null)
          if (!now?.session) throw refuse('need-start')
          return (await ask('backup.gate', {}, now.session)).data
        }
        button(make, 'Tải bản sao lưu về', async () => {
          let blob
          try { blob = await globalThis.ZaloBackup.create(gate, state().account) } catch (error) { throw error.code in BACKUP ? told(error, BACKUP) : error }
          save(blob, `sao-luu-zalo-${dayOf(Date.now()).replaceAll('-', '')}.json`)
          toast('Đã tải bản sao lưu.')
          const now = await globalThis.chrome.runtime.sendMessage({ type: 'get-state' }).catch(() => null)
          if (now?.session) { await ask('backup.done', { kind: 'create' }, now.session); restart() }
        }, 'primary').style.justifySelf = 'start'

        const back = card('Khôi phục')
        node('p', 'Thay toàn bộ khách, thẻ, ghi chú, nhắc việc, tin mẫu và tin của tài khoản này bằng dữ liệu trong file. Số lần đã hỏi Zalo trong ngày và danh sách người không muốn liên hệ được giữ nguyên.', back)
        const found = node('div'); found.style.cssText = 'display:grid;gap:12px'
        const input = picker(back, 'Chọn bản sao lưu', '.json', async file => {
          input.value = ''; found.replaceChildren(node('p', 'Đang kiểm tra file…'))
          const { account } = state()
          let read
          try { read = await globalThis.ZaloBackup.inspect(file, { uid: account }) } catch (error) { found.replaceChildren(); node('p', BACKUP[error.code] || BACKUP['bad-file'], found, 'warnbox').setAttribute('role', 'alert'); return }
          found.replaceChildren(); const { customers, notes, messages, replies } = read.counts
          node('p', `Bản sao lưu lúc ${T.time(read.createdAt)}: ${customers} khách, ${notes} ghi chú, ${replies} tin mẫu, ${messages} tin.`, found)
          button(found, 'Khôi phục từ file này', async () => {
            if (!confirm('Thay toàn bộ dữ liệu của tài khoản này trên máy bằng dữ liệu trong file?')) return
            let done
            try { done = await globalThis.ZaloBackup.restore(read.data, gate, account) } catch (error) { throw error.code in BACKUP ? told(error, BACKUP) : error }
            toast(`Đã khôi phục ${done.restored} dòng${done.droppedHidden ? `, bỏ ${done.droppedHidden} dòng của chat đang ẩn` : ''}.`)
            const now = await globalThis.chrome.runtime.sendMessage({ type: 'get-state' }).catch(() => null)
            if (now?.session) await ask('backup.done', { kind: 'restore' }, now.session)
            restart()
          }, 'primary').style.justifySelf = 'start'
        })
        back.append(found)
      },
    }
  }
})()
