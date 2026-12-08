"""Land area units on Sri Lankan survey plans.

Only conversions with a fixed definition are provided. Lachchams, kulies and other local or historical units are
kept exactly as stated: their size differs by area and period, so BuildMind does not convert them.
"""
import re

# Fixed definitions: 1 perch = 30.25 square yards; 40 perches = 1 rood; 4 roods = 1 acre; 1 ft = 0.3048 m.
PERCH_M2 = 25.29285264
ROOD_M2 = 40 * PERCH_M2
ACRE_M2 = 160 * PERCH_M2
HECTARE_M2 = 10_000.0
SQUARE_FOOT_M2 = 0.09290304

CONVERSION_M2 = {"m2": 1.0, "ft2": SQUARE_FOOT_M2, "perch": PERCH_M2, "rood": ROOD_M2, "acre": ACRE_M2,
                 "hectare": HECTARE_M2}

_UNITS: tuple[tuple[str, str], ...] = (
    ("m2", r"(?:sq(?:uare|r)?\.?\s*(?:met(?:er|re)s?|mtrs?\.?|m\.?)|m2|m²|sqm\.?|சதுர\s*மீற்றர்|වර්ග\s*මීටර්)"),
    ("ft2", r"(?:sq(?:uare|r)?\.?\s*(?:feet|foot|ft\.?)|ft2|ft²)"),
    ("perch", r"(?:perch(?:es)?|perc?h\.|பேர்ச்(?:சஸ்)?|පර්චස්)"),
    ("rood", r"(?:roods?)"),
    ("acre", r"(?:acres?|ஏக்கர்|අක්කර)"),
    ("hectare", r"(?:hectares?|hec\.|ha\.?|ஹெக்டேயர்|හෙක්ටයාර)"),
    ("lachcham", r"(?:lachchams?|lacham|laccham|lms?\.?|பரப்பு|லாச்சம்)"),
    ("kuli", r"(?:kul(?:i|y)(?:es|s)?|kuzhis?|குழி)"),
)

UNIT_PATTERN = "|".join(f"(?:{pattern})" for _, pattern in _UNITS)


def parse_area_unit(text: str) -> str | None:
    """The unit a label names, or None. The whole label must be a unit (optionally with a qualifier like (V.C))."""
    cleaned = re.sub(r"\(\s*[PV]\.?\s*C\.?\s*\)", "", text or "", flags=re.IGNORECASE).strip(" .:\t").lower()
    for unit, pattern in _UNITS:
        if re.fullmatch(pattern.rstrip(), cleaned + ".", re.IGNORECASE) or re.fullmatch(pattern, cleaned, re.IGNORECASE):
            return unit
    return None


def culture(text: str) -> str | None:
    """The Jaffna measuring custom written beside lachchams: V.C (varagu) or P.C (paddy)."""
    match = re.search(r"\(?\b([PV])\.?\s*C\b\.?\)?", text or "", re.IGNORECASE)
    return f"{match.group(1).upper()}C" if match else None


_SMALL = ("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen "
          "seventeen eighteen nineteen").split()
_TENS = {"twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60, "seventy": 70, "eighty": 80,
         "ninety": 90}


def parse_number_words(text: str) -> float | None:
    """'Thirteen decimal One One' is 13.11. Any unknown word means no number."""
    words = [w for w in re.split(r"[\s-]+", (text or "").strip().lower()) if w and w != "and"]
    if not words:
        return None
    if "decimal" in words or "point" in words:
        cut = words.index("decimal" if "decimal" in words else "point")
        whole = parse_number_words(" ".join(words[:cut])) if cut else 0
        digits = [_SMALL.index(w) for w in words[cut + 1:] if w in _SMALL[:10]]
        if whole is None or len(digits) != len(words) - cut - 1 or not digits:
            return None
        return float(f"{int(whole)}.{''.join(map(str, digits))}")
    total = current = 0
    for word in words:
        if word in _SMALL:
            current += _SMALL.index(word)
        elif word in _TENS:
            current += _TENS[word]
        elif word == "hundred":
            current = max(current, 1) * 100
        elif word == "thousand":
            total, current = total + max(current, 1) * 1000, 0
        else:
            return None
    return float(total + current)
