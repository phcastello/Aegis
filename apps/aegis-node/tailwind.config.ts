// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
import type { Config } from 'tailwindcss'

export default {
  content: ['./index.html', './src/**/*.{vue,ts,tsx}', '../../packages/aegis-client/src/**/*.{vue,ts,tsx}'],
  theme: {
    extend: {
      fontFamily: {
        body: ['Inter', 'sans-serif'],
      },
    },
  },
  plugins: [],
} satisfies Config
