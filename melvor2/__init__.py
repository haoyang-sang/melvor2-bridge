"""Read and control Melvor Idle 2 through the MelvorBridge mod."""
from .client import BridgeError, Client

__all__ = ["BridgeError", "Client"]
__version__ = "0.2.1"
