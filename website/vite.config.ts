import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig({
  plugins: [react(), tailwindcss()],
  base: './',
  build: {
    target: 'es2020',
    cssTarget: ['safari13', 'chrome83', 'firefox78'],
    outDir: 'dist',
    sourcemap: false,
  },
});
