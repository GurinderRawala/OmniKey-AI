import { defineConfig } from 'vitest/config';
import path from 'path';

export default defineConfig({
  test: {
    environment: 'node',
    include: ['src/**/__tests__/**/*.test.ts'],
    globals: false,
    // Each test file gets its own isolated module graph; matches Jest semantics
    // and keeps `vi.mock` / `vi.doMock` scoping predictable.
    isolate: true,
    // Runs before each test file, including its top-level application imports.
    setupFiles: [path.resolve(__dirname, 'test/setup.ts')],
  },
});
