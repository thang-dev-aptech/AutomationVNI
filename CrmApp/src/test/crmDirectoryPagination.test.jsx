import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import CustomerList from '../features/customers/components/CustomerList'
import { customerApi } from '../features/customers/api/customerApi'
import { inboxApi } from '../features/inbox/api/inboxApi'
import crmApi from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'

/**
 * CRM-007 — phân trang danh sách khách và tải đủ Page theo hợp đồng index/size.
 * AC: crm-profile-care-test, crm-inbox-list-test. Bug PCS 098c3f05.
 */
describe('CRM-007 — phân trang khách và bộ chọn Page', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin',
      email: 'admin@vni.local',
      userName: 'AdminUser',
      roles: ['Admin', 'Reviewer'],
    })
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  const makeCustomers = (count, offset = 0) =>
    Array.from({ length: count }, (_, i) => {
      const n = offset + i + 1
      return {
        id: `cust-${n}`,
        displayName: `Khách ${n}`,
        phoneE164: n % 2 === 0 ? `+8490000${String(n).padStart(4, '0')}` : null,
        identityCount: 1,
        createdAt: '2026-10-06T10:00:00Z',
      }
    })

  describe('Bug 4b314552 — nhập CSV giữ tóm tắt kết quả trong modal', () => {
    it('xác nhận nhập xong: modal vẫn mở, hiện số đã tạo/bỏ qua/không hợp lệ, danh sách tải lại; Đóng mới đóng', async () => {
      const filterSpy = vi.spyOn(customerApi, 'filter').mockResolvedValue({ items: makeCustomers(2), total: 2, index: 1, size: 50 })
      vi.spyOn(customerApi, 'importPreview').mockResolvedValue({
        totalRows: 4, createCount: 2, duplicatePhoneCount: 1, invalidCount: 1, rows: [],
      })
      vi.spyOn(customerApi, 'importCommit').mockResolvedValue({
        created: 2, skippedDuplicatePhone: 1, invalid: 1, createdCustomerIds: [],
      })

      render(
        <MemoryRouter>
          <CustomerList onSelectCustomer={vi.fn()} />
        </MemoryRouter>,
      )
      await waitFor(() => expect(filterSpy).toHaveBeenCalled())

      fireEvent.click(screen.getByTestId('btn-import-csv'))
      const file = new File(['name\nA'], 'khach.csv', { type: 'text/csv' })
      fireEvent.change(screen.getByTestId('csv-file-input'), { target: { files: [file] } })
      fireEvent.click(screen.getByTestId('btn-csv-preview'))
      fireEvent.click(await screen.findByTestId('btn-csv-commit'))

      const summary = await screen.findByTestId('csv-commit-success')
      expect(summary).toHaveTextContent('Đã tạo mới 2 khách hàng')
      expect(summary).toHaveTextContent('Bỏ qua 1 số trùng lặp')
      expect(summary).toHaveTextContent('1 dòng không hợp lệ')
      await waitFor(() => expect(filterSpy.mock.calls.length).toBeGreaterThanOrEqual(2))
      expect(screen.getByTestId('csv-import-modal')).toBeInTheDocument()

      fireEvent.click(screen.getByTestId('btn-csv-cancel'))
      expect(screen.queryByTestId('csv-import-modal')).not.toBeInTheDocument()
    })
  })

  describe('Review 42179a9 — tóm tắt CSV luôn đủ ba số', () => {
    it('bỏ qua trùng và không hợp lệ bằng 0 vẫn hiện số 0', async () => {
      vi.spyOn(customerApi, 'filter').mockResolvedValue({ items: [], total: 0, index: 1, size: 50 })
      vi.spyOn(customerApi, 'importPreview').mockResolvedValue({
        totalRows: 1, createCount: 1, duplicatePhoneCount: 0, invalidCount: 0, rows: [],
      })
      vi.spyOn(customerApi, 'importCommit').mockResolvedValue({
        created: 1, skippedDuplicatePhone: 0, invalid: 0, createdCustomerIds: [],
      })
      render(<MemoryRouter><CustomerList onSelectCustomer={vi.fn()} /></MemoryRouter>)
      fireEvent.click(await screen.findByTestId('btn-import-csv'))
      fireEvent.change(screen.getByTestId('csv-file-input'), {
        target: { files: [new File(['name\nA'], 'k.csv', { type: 'text/csv' })] },
      })
      fireEvent.click(screen.getByTestId('btn-csv-preview'))
      fireEvent.click(await screen.findByTestId('btn-csv-commit'))
      const summary = await screen.findByTestId('csv-commit-success')
      expect(summary).toHaveTextContent('Đã tạo mới 1 khách hàng')
      expect(summary).toHaveTextContent('Bỏ qua 0 số trùng lặp')
      expect(summary).toHaveTextContent('0 dòng không hợp lệ')
    })
  })

  describe('CustomerList pagination', () => {
    it('gửi index/size, trang 1 thấy 50 khách đầu, trang 2 thấy khách 51', async () => {
      const all = makeCustomers(51)
      const filterSpy = vi.spyOn(customerApi, 'filter').mockImplementation(async (req) => {
        const index = req.index ?? 1
        const size = req.size ?? 20
        const start = (index - 1) * size
        return {
          items: all.slice(start, start + size),
          total: all.length,
          index,
          size,
        }
      })

      render(
        <MemoryRouter>
          <CustomerList onSelectCustomer={vi.fn()} />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(filterSpy).toHaveBeenCalledWith(
          expect.objectContaining({ index: 1, size: 50 }),
        )
      })
      await waitFor(() => {
        expect(screen.getByTestId('customer-name-cust-1')).toBeInTheDocument()
        expect(screen.getByTestId('customer-name-cust-50')).toBeInTheDocument()
        expect(screen.queryByTestId('customer-name-cust-51')).not.toBeInTheDocument()
      })
      expect(screen.getByTestId('customer-pagination-info')).toHaveTextContent('1 - 50 / 51')

      fireEvent.click(screen.getByTestId('btn-next-page'))

      await waitFor(() => {
        expect(filterSpy).toHaveBeenCalledWith(
          expect.objectContaining({ index: 2, size: 50 }),
        )
        expect(screen.getByTestId('customer-name-cust-51')).toBeInTheDocument()
        expect(screen.queryByTestId('customer-name-cust-1')).not.toBeInTheDocument()
      })
      expect(screen.getByTestId('customer-pagination-info')).toHaveTextContent('51 - 51 / 51')
    })

    it('đổi bộ lọc hoặc tìm kiếm reset về trang 1 và chỉ áp dụng keyword đã submit', async () => {
      const filterSpy = vi.spyOn(customerApi, 'filter').mockImplementation(async (req) => ({
        items: makeCustomers(Math.min(50, 51)),
        total: 51,
        index: req.index ?? 1,
        size: req.size ?? 50,
      }))

      render(
        <MemoryRouter>
          <CustomerList onSelectCustomer={vi.fn()} />
        </MemoryRouter>,
      )

      await waitFor(() => expect(filterSpy).toHaveBeenCalled())
      fireEvent.click(screen.getByTestId('btn-next-page'))
      await waitFor(() => {
        expect(filterSpy).toHaveBeenCalledWith(expect.objectContaining({ index: 2 }))
      })

      filterSpy.mockClear()
      fireEvent.change(screen.getByTestId('customer-search-input'), { target: { value: 'Nguyễn' } })
      // Chưa submit: đổi hasPhone vẫn gửi keyword=null và index=1
      fireEvent.change(screen.getByTestId('customer-filter-has-phone'), { target: { value: 'false' } })
      await waitFor(() => {
        expect(filterSpy).toHaveBeenCalledWith(
          expect.objectContaining({ hasPhone: false, index: 1, keyword: null }),
        )
      })

      fireEvent.click(screen.getByTestId('btn-search-customer'))
      await waitFor(() => {
        expect(filterSpy).toHaveBeenCalledWith(
          expect.objectContaining({ keyword: 'Nguyễn', index: 1 }),
        )
      })
    })

    it('bỏ qua phản hồi tới muộn khi bộ lọc đã đổi', async () => {
      let resolveFirst
      const firstPromise = new Promise((resolve) => {
        resolveFirst = resolve
      })
      const filterSpy = vi.spyOn(customerApi, 'filter').mockImplementationOnce(() => firstPromise)

      render(
        <MemoryRouter>
          <CustomerList onSelectCustomer={vi.fn()} />
        </MemoryRouter>,
      )

      await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(1))

      filterSpy.mockResolvedValueOnce({
        items: [{ id: 'cust-new', displayName: 'Mới', identityCount: 1, createdAt: '2026-10-06T10:00:00Z' }],
        total: 1,
        index: 1,
        size: 50,
      })

      fireEvent.change(screen.getByTestId('customer-filter-has-phone'), { target: { value: 'true' } })

      await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(2))
      await waitFor(() => {
        expect(screen.getByTestId('customer-name-cust-new')).toBeInTheDocument()
      })

      await act(async () => {
        resolveFirst({
          items: [{ id: 'cust-stale', displayName: 'Cũ', identityCount: 1, createdAt: '2026-10-06T10:00:00Z' }],
          total: 1,
          index: 1,
          size: 50,
        })
        await Promise.resolve()
      })

      expect(screen.queryByTestId('customer-name-cust-stale')).not.toBeInTheDocument()
      expect(screen.getByTestId('customer-name-cust-new')).toBeInTheDocument()
    })

    it('khi total giảm sau xoá thì tải lại trang hợp lệ', async () => {
      const filterSpy = vi.spyOn(customerApi, 'filter')
        .mockResolvedValueOnce({
          items: makeCustomers(1, 50),
          total: 51,
          index: 2,
          size: 50,
        })
        .mockResolvedValueOnce({
          items: makeCustomers(50),
          total: 51,
          index: 1,
          size: 50,
        })
        .mockResolvedValue({
          items: makeCustomers(50),
          total: 50,
          index: 1,
          size: 50,
        })

      // First paint: empty then we navigate — seed with page1 first by calling remount sequence
      // Simpler: start page1, go page2, delete
      filterSpy.mockReset()
      let call = 0
      filterSpy.mockImplementation(async (req) => {
        call += 1
        if (call === 1) {
          return { items: makeCustomers(50), total: 51, index: 1, size: 50 }
        }
        if (call === 2) {
          return { items: makeCustomers(1, 50), total: 51, index: 2, size: 50 }
        }
        // after delete on page 2 — component should request a valid page
        return { items: makeCustomers(50), total: 50, index: req.index, size: 50 }
      })
      vi.spyOn(customerApi, 'softDelete').mockResolvedValue({})
      vi.spyOn(window, 'confirm').mockReturnValue(true)

      render(
        <MemoryRouter>
          <CustomerList onSelectCustomer={vi.fn()} />
        </MemoryRouter>,
      )

      await waitFor(() => expect(screen.getByTestId('customer-name-cust-1')).toBeInTheDocument())
      fireEvent.click(screen.getByTestId('btn-next-page'))
      await waitFor(() => expect(screen.getByTestId('customer-name-cust-51')).toBeInTheDocument())

      fireEvent.click(screen.getByTestId('customer-actions-cust-51'))
      fireEvent.click(await screen.findByTestId('btn-hide-customer-cust-51'))
      fireEvent.click(screen.getByRole('button', { name: 'Xác nhận' }))

      await waitFor(() => {
        const lastCall = filterSpy.mock.calls[filterSpy.mock.calls.length - 1][0]
        expect(lastCall.index).toBeLessThanOrEqual(1)
        expect(screen.getByTestId('customer-pagination-info').textContent).toMatch(/\/ 50/)
      })
    })
  })

  describe('inboxApi.listChannels phân trang', () => {
    const originalAdapter = crmApi.defaults.adapter

    afterEach(() => {
      crmApi.defaults.adapter = originalAdapter
    })

    it('ghép nhiều trang theo Total và chọn được Page cuối (201)', async () => {
      const all = Array.from({ length: 201 }, (_, i) => ({
        id: `ch-${i + 1}`,
        pageName: `Page ${i + 1}`,
      }))

      crmApi.defaults.adapter = vi.fn(async (config) => {
        const body = JSON.parse(config.data)
        expect(body).toEqual(expect.objectContaining({ index: expect.any(Number), size: expect.any(Number) }))
        expect(body.pageSize).toBeUndefined()
        const size = body.size
        const index = body.index
        const start = (index - 1) * size
        return {
          data: {
            success: true,
            data: {
              items: all.slice(start, start + size),
              total: all.length,
              index,
              size,
            },
          },
          status: 200,
          statusText: 'OK',
          headers: {},
          config,
        }
      })

      const channels = await inboxApi.listChannels()
      expect(channels).toHaveLength(201)
      expect(channels[0].id).toBe('ch-1')
      expect(channels[200].id).toBe('ch-201')
      expect(crmApi.defaults.adapter.mock.calls.length).toBeGreaterThanOrEqual(3)
    })

    it('lỗi giữa chừng không trả nửa danh sách như thành công', async () => {
      let call = 0
      crmApi.defaults.adapter = vi.fn(async (config) => {
        call += 1
        if (call === 1) {
          return {
            data: {
              success: true,
              data: {
                items: Array.from({ length: 100 }, (_, i) => ({ id: `ch-${i + 1}` })),
                total: 201,
                index: 1,
                size: 100,
              },
            },
            status: 200,
            statusText: 'OK',
            headers: {},
            config,
          }
        }
        const error = new Error('Request failed with status code 500')
        error.config = config
        error.response = { status: 500, data: { message: 'boom' }, config, headers: {} }
        throw error
      })

      await expect(inboxApi.listChannels()).rejects.toBeTruthy()
    })

    it('dừng khi trang rỗng hoặc không tiến triển (tránh vòng lặp vô hạn)', async () => {
      crmApi.defaults.adapter = vi.fn(async (config) => {
        const body = JSON.parse(config.data)
        return {
          data: {
            success: true,
            data: {
              items: body.index === 1
                ? Array.from({ length: 50 }, (_, i) => ({ id: `ch-${i + 1}` }))
                : Array.from({ length: 50 }, (_, i) => ({ id: `ch-${i + 1}` })), // trùng ID → không tiến
              total: 500,
              index: body.index,
              size: body.size,
            },
          },
          status: 200,
          statusText: 'OK',
          headers: {},
          config,
        }
      })

      const channels = await inboxApi.listChannels()
      expect(channels).toHaveLength(50)
      expect(crmApi.defaults.adapter.mock.calls.length).toBeLessThanOrEqual(3)
    })
  })
})
