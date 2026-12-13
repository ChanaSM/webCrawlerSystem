import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [react()],
  server: {
    // Same-origin /api in dev, as nginx does in compose.
    proxy: { '/api': 'http://localhost:8080' },
  },
});
