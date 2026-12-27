// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { reactive } from 'vue';

// Picture URLs that already loaded once in this session. A tile or the viewer that has nothing else
// to show uses any of them, so a box never waits for a copy that another place already fetched.
export const loadedImages = reactive(new Set<string>());
