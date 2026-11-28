"""Check the real blinking Windows caret against the chip's UI Automation bounds."""
import argparse
import json
from pathlib import Path

from PIL import Image, ImageChops, ImageStat


def check(folder, baseline, capture):
    cases = ["end"] if baseline else ["end", "middle", "begin", "wrapped"]
    for case in cases:
        bounds = json.loads((folder / f"{case}.json").read_text(encoding="utf-8-sig"))
        frames = [Image.open(f).convert("RGB") for f in sorted(folder.glob(f"{case}-*.png"))]
        left, top, right, bottom = [round(bounds[k]) for k in ("left", "top", "right", "bottom")]
        region = (left - 4, top - 3, right + 5, bottom + 3)
        first = frames[0].crop(region)
        for frame in frames[1:]:
            second = frame.crop(region)
            box = ImageChops.difference(first, second).getbbox()
            if box and 1 <= box[2]-box[0] <= 2 and box[3]-box[1] >= (bottom-top)*.65:
                break
        else:
            raise AssertionError(f"{case}: no pair of frames shows the blinking caret")
        x = box[0] + region[0]
        edge = left if baseline else right
        print(f"{case}: chip x={left}..{right}, y={top}..{bottom}; blinking caret x={x}")
        assert abs(x-edge)<=2, f"{case}: measured caret x={x}, expected edge x={edge}"
        if capture and case=="end":
            # Take the blink-on frame for the light theme used by the native fixture.
            score = lambda img: sum(ImageStat.Stat(img.crop(box)).sum)
            (frames[0] if score(first)<score(second) else frame).save(capture)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--baseline", action="store_true", help="Assert the RC3.1 defect at the left edge")
    parser.add_argument("--capture", type=Path, help="Save the whole window with its caret visible")
    args=parser.parse_args()
    check(args.folder, args.baseline, args.capture)
