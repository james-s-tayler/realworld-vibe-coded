// React exports `act` (which @testing-library/react's act-compat requires)
// only from its DEVELOPMENT build. A host environment carrying
// NODE_ENV=production makes `require('react')` resolve the production build,
// where `act` is absent — every test then fails with "React.act is not a
// function". Vitest runs tests in test mode; pin NODE_ENV before any module
// resolution so the suite is host-environment independent.
process.env.NODE_ENV = 'test'

import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'
import TrxReporter from 'vitest-trx-results-processor'

// https://vitejs.dev/config/
export default defineConfig({
  plugins: [react()],
  test: {
    globals: true,
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    reporters: [
      'default',
      new TrxReporter({
        outputFile: '../../Reports/Client/Results/test-results.trx',
      }),
    ],
    coverage: {
      provider: 'v8',
      reporter: ['cobertura', 'html', 'text'],
      reportsDirectory: '../../Reports/Client/Results/coverage',
    },
  },
})
