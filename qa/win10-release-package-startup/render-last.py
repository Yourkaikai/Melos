from pathlib import Path
from PIL import Image
import sys
p=Path(sys.argv[1])
Image.open(p).save(sys.argv[2],format="PNG")
