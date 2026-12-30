# SPDX-License-Identifier: AGPL-3.0-or-later
"""Starts SearXNG on this PC only. Usage: python run.py <port>"""
import sys

from granian import Granian
from granian.constants import Interfaces

if __name__ == "__main__":
    Granian("searx.webapp:app", address="127.0.0.1", port=int(sys.argv[1]), interface=Interfaces.WSGI, workers=1).serve()
