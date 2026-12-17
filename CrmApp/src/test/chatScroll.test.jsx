import React, { useLayoutEffect } from 'react'
import { act, cleanup, fireEvent, render } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import useChatScroll from '../features/inbox/components/useChatScroll'

let height, observer, api
const message = (id, text = id, isFromPage = false) => ({ id, text, isFromPage })
function Harness({ kind = 1, entries = [], loading = false, ready = true }) {
  const detail = ready ? (kind === 1 ? { conversation: { messages: entries } } : { thread: { replies: entries } }) : null
  const { ref, startSend, finishSend, stopFollowing } = useChatScroll({ kind, detail, loading })
  useLayoutEffect(() => { api = { startSend, finishSend, stopFollowing } })
  return <div ref={ref} data-testid="scroll" />
}
beforeEach(() => {
  height = 1000
  Object.defineProperty(HTMLElement.prototype, 'scrollHeight', { configurable: true, get: () => height })
  Object.defineProperty(HTMLElement.prototype, 'clientHeight', { configurable: true, get: () => 200 })
  HTMLElement.prototype.scrollTo = vi.fn(function ({ top, behavior }) { if (behavior === 'auto') this.scrollTop = top })
  window.matchMedia = vi.fn(() => ({ matches: false }))
  globalThis.ResizeObserver = class {
    constructor(callback) { observer = { callback, disconnect: vi.fn() }; return { observe: vi.fn(), disconnect: observer.disconnect } }
  }
})
afterEach(() => { cleanup(); delete globalThis.ResizeObserver; vi.restoreAllMocks() })

describe('chat scroll', () => {
  it('opens messages at the end after loading and comments at the start', () => {
    const view = render(<Harness loading ready={false} />)
    const node = view.getByTestId('scroll')
    view.rerender(<Harness entries={[message('1')]} />)
    expect(node.scrollTop).toBe(1000)
    view.unmount()
    const comments = render(<Harness kind={2} entries={[message('1')]} />)
    expect(comments.getByTestId('scroll').scrollTop).toBe(0)
  })
  it('scrolls after success when the sent message arrives before or after the result', () => {
    const first = [message('1')]
    const view = render(<Harness entries={first} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 0; fireEvent.scroll(node)
    act(() => api.startSend('hello'))
    view.rerender(<Harness entries={[...first, message('2', 'hello', true)]} />)
    expect(node.scrollTop).toBe(0)
    act(() => api.finishSend('success'))
    expect(node.scrollTo).toHaveBeenLastCalledWith({ top: 1000, behavior: 'smooth' })
    act(() => { api.stopFollowing(); api.startSend('again'); api.finishSend('success') })
    view.rerender(<Harness entries={[...first, message('2', 'hello', true), message('3', 'again', true)]} />)
    expect(node.scrollTo).toHaveBeenLastCalledWith({ top: 1000, behavior: 'smooth' })
  })
  it('cancels the pending send scroll when the user jumps to a quoted message', () => {
    const first = [message('1')]
    const view = render(<Harness entries={first} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 0; fireEvent.scroll(node)
    act(() => api.startSend('hello'))
    act(() => api.stopFollowing())
    node.scrollTo.mockClear()
    view.rerender(<Harness entries={[...first, message('2', 'hello', true)]} />)
    act(() => api.finishSend('success'))
    expect(node.scrollTo).not.toHaveBeenCalled()
    expect(node.scrollTop).toBe(0)
  })
  it('clears failed or uncertain sends and respects reduced motion', () => {
    window.matchMedia = vi.fn(() => ({ matches: true }))
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 0; fireEvent.scroll(node)
    act(() => { api.startSend('failed'); api.finishSend('error') })
    view.rerender(<Harness entries={[message('1'), message('2', 'failed', true)]} />)
    expect(node.scrollTop).toBe(0)
    act(() => { api.startSend('ok'); api.finishSend('success') })
    view.rerender(<Harness entries={[message('1'), message('2', 'failed', true), message('3', 'ok', true)]} />)
    expect(node.scrollTo).toHaveBeenLastCalledWith({ top: 1000, behavior: 'auto' })
  })
  it('follows new tail only when near the end, and ignores changes without a new tail', () => {
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 720; fireEvent.scroll(node)
    height = 1100
    view.rerender(<Harness entries={[message('1'), message('2')]} />)
    expect(node.scrollTop).toBe(1100)
    node.scrollTop = 0; fireEvent.scroll(node)
    view.rerender(<Harness entries={[message('1'), message('2'), message('3')]} />)
    expect(node.scrollTop).toBe(0)
    node.scrollTop = 900; fireEvent.scroll(node)
    node.scrollTo.mockClear()
    view.rerender(<Harness entries={[message('1', 'updated'), message('2'), message('3')]} />)
    expect(node.scrollTo).not.toHaveBeenCalled()
  })
  it('tracks resize and loading refresh only while following, and disconnects', () => {
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    height = 1200; act(() => observer.callback())
    expect(node.scrollTop).toBe(1200)
    node.scrollTop = 0; fireEvent.scroll(node)
    height = 1400; act(() => observer.callback())
    expect(node.scrollTop).toBe(0)
    view.rerender(<Harness loading entries={[message('1')]} />)
    view.rerender(<Harness entries={[message('1')]} />)
    expect(node.scrollTop).toBe(0)
    view.unmount()
    expect(observer.disconnect).toHaveBeenCalled()
  })
  it('handles reload near the end and works without ResizeObserver', () => {
    delete globalThis.ResizeObserver
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    view.rerender(<Harness loading entries={[message('1')]} />)
    height = 1500
    view.rerender(<Harness entries={[message('1')]} />)
    expect(node.scrollTop).toBe(1500)
  })
  it('keeps a quote jump from being undone by scroll and resize events', () => {
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    act(() => api.stopFollowing())
    node.scrollTop = 790; fireEvent.scroll(node)
    height = 1200; act(() => observer.callback())
    expect(node.scrollTop).toBe(790)
  })
  it('continues smooth following through updates and stops on user navigation or quote jump', () => {
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    act(() => { api.startSend('ok'); api.finishSend('success') })
    view.rerender(<Harness entries={[message('1'), message('2', 'ok', true)]} />)
    height = 1300; act(() => observer.callback())
    expect(node.scrollTo).toHaveBeenLastCalledWith({ top: 1300, behavior: 'smooth' })
    fireEvent.wheel(node)
    node.scrollTop = 0
    node.scrollTo.mockClear()
    height = 1400; act(() => observer.callback())
    expect(node.scrollTo).not.toHaveBeenCalled()
    act(() => api.stopFollowing())
    view.rerender(<Harness entries={[message('1'), message('2'), message('3')]} />)
    expect(node.scrollTop).toBe(0)
  })
  it('restores the reading position when the same conversation reloads', () => {
    const list = [message('1'), message('2')]
    const view = render(<Harness entries={list} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 300; fireEvent.scroll(node)
    view.rerender(<Harness loading entries={list} />)
    node.scrollTop = 0; fireEvent.scroll(node)
    view.rerender(<Harness entries={list} />)
    expect(node.scrollTop).toBe(300)
    act(() => api.startSend())
    view.rerender(<Harness loading entries={list} />)
    node.scrollTop = 0; fireEvent.scroll(node)
    view.rerender(<Harness entries={[...list, message('3', 'nội dung máy chủ đã đổi', true)]} />)
    expect(node.scrollTop).toBe(300)
    act(() => api.finishSend('success'))
    expect(node.scrollTo).toHaveBeenLastCalledWith({ top: 1000, behavior: 'smooth' })
  })
  it.each(['wheel', 'touchStart'])('keeps following after a %s while already at the end', (name) => {
    const view = render(<Harness entries={[message('1')]} />)
    const node = view.getByTestId('scroll')
    node.scrollTop = 800; fireEvent.scroll(node)
    fireEvent[name](node)
    height = 1100
    view.rerender(<Harness entries={[message('1'), message('2')]} />)
    expect(node.scrollTop).toBe(1100)
  })
})
