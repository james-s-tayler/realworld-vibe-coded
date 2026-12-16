import '@testing-library/jest-dom'
import '../i18n/i18n'

// Node 26 exposes its own experimental `localStorage`/`sessionStorage`
// globals (undefined unless --localstorage-file is provided). Vitest's
// global population skips keys already present on the global object, so
// jsdom's storage never reaches the tests and `localStorage.clear()`
// fails. Bind jsdom's storage explicitly; a no-op on Node versions
// without the built-ins (the repo's CI runs Node 20).
const jsdomWindow = (globalThis as { jsdom?: { window: Window & typeof globalThis } }).jsdom?.window
if (jsdomWindow && globalThis.localStorage === undefined) {
  Object.defineProperty(globalThis, 'localStorage', {
    value: jsdomWindow.localStorage,
    configurable: true,
    writable: true,
  })
  Object.defineProperty(globalThis, 'sessionStorage', {
    value: jsdomWindow.sessionStorage,
    configurable: true,
    writable: true,
  })
}

// Polyfill for ResizeObserver (required by Carbon Design System components)
global.ResizeObserver = class ResizeObserver {
  observe() {}
  unobserve() {}
  disconnect() {}
}

// Polyfill for matchMedia (required by Carbon Design System components)
Object.defineProperty(window, 'matchMedia', {
  writable: true,
  value: (query: string) => ({
    matches: false,
    media: query,
    onchange: null,
    addListener: () => {}, // deprecated
    removeListener: () => {}, // deprecated
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => true,
  }),
})