// PM2 sozlamasi: pm2 startOrReload ecosystem.config.cjs
// Port, baza va boshqa qiymatlar shu papkadagi .env faylidan o'qiladi (server o'zi o'qiydi).
module.exports = {
  apps: [
    {
      name: 'tim-kiosk',
      cwd: __dirname,
      script: 'dist/index.js',
      instances: 1, // Kiosklar bilan aloqa xotirada saqlanadi: bir nechta nusxa ishlatib bo'lmaydi.
      exec_mode: 'fork',
      env: { NODE_ENV: 'production' },
      max_memory_restart: '512M',
      restart_delay: 3000,
      kill_timeout: 10000,
      time: true,
    },
  ],
};
