#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

from publish_dev import main, Blocked
import sys

if __name__ == "__main__":
    try:
        main()
    except (Blocked, KeyboardInterrupt) as error:
        print("publish-dev blocked: " + str(error), file=sys.stderr)
        sys.exit(1)
