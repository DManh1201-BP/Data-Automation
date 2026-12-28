import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// The built files go straight into the API project, which serves them.
export default defineConfig({
  plugins: [react()],
  build: { outDir: '../src/Idp.Api/wwwroot', emptyOutDir: true },
  server: { port: 5173, proxy: { '/api': 'http://localhost:5080' } },
})
