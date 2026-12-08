import react from '@vitejs/plugin-react'
import { defineConfig, loadEnv } from 'vite'

// https://vite.dev/config/
export default defineConfig(({ mode }) => {
  // BF-31: the API address is a setting, not hard-coded.
  // "npm run dev" uses the default (the API running on this laptop).
  // "npm run dev:live" loads frontend/.env.live, which points at our Azure API.
  const env = loadEnv(mode, process.cwd(), '')
  const apiTarget = env.VITE_API_TARGET || 'http://localhost:8080'

  return {
    plugins: [react()],
    server: {
      proxy: {
        '/api': {
          target: apiTarget,
          changeOrigin: true,
          secure: true,
        },
        // Registration's login service (avoids browser CORS problems)
        '/registration-api': {
          target: 'https://cm-rs-api-gbgrffa8h5e5fdcy.canadaeast-01.azurewebsites.net',
          changeOrigin: true,
          secure: true,
          rewrite: (path) => path.replace(/^\/registration-api/, ''),
        },
      },
    },
  }
})