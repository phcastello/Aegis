#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

from publish_dev import main, Blocked
import sys

if __name__ == "__main__":
    try:
        main()
    except (Blocked, KeyboardInterrupt) as error:
        print("publish-dev blocked: " + str(error), file=sys.stderr)
        sys.exit(1)
