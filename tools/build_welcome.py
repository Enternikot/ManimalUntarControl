"""live's season 2 welcome pictures -> Client/paint/welcome1-6.dxt5

python tools/build_welcome.py <folder with page1.png ... page6.png>
the pngs are sprites 1_Block_UNTARControl ... 6_Block_Leagues out of a copy of live's resources.assets"""
import pathlib
import sys

from PIL import Image
from UnityPy.enums import TextureFormat
from UnityPy.export.Texture2DConverter import image_to_texture2d

OUT = pathlib.Path(__file__).resolve().parent.parent / 'Client/paint'
for n in range(1, 7):
    # the format wants sides that divide by four
    picture = Image.open(pathlib.Path(sys.argv[1]) / f'page{n}.png').convert('RGBA').resize((1052, 616), Image.LANCZOS)
    data, form = image_to_texture2d(picture, TextureFormat.DXT5)
    assert form == TextureFormat.DXT5 and len(data) == 1052 * 616
    (OUT / f'welcome{n}.dxt5').write_bytes(data)
    print(n, len(data))
