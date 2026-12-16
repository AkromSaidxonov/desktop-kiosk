import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// Dev rejimda /api so'rovlari lokal serverga yo'naltiriladi.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    // ws: true — masofaviy ekran WebSocket'i ham proksi orqali o'tadi.
    proxy: { '/api': { target: 'http://localhost:8080', changeOrigin: true, ws: true } },
  },
});
