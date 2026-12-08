"""Sri Lankan provinces and districts with English, Tamil and Sinhala names and common spellings.

Used only to normalise names that a document or a customer actually wrote. The original text is always kept;
an unknown name stays unknown rather than being replaced by a near one.
"""
import re
import unicodedata

PROVINCES: dict[str, tuple[str, ...]] = {
    "central": ("Central", "மத்திய", "මධ්‍යම"),
    "eastern": ("Eastern", "East", "கிழக்கு", "නැගෙනහිර"),
    "north-central": ("North Central", "வட மத்திய", "வடமத்திய", "උතුරු මැද"),
    "northern": ("Northern", "North", "வடக்கு", "வட", "උතුරු", "උතුර"),
    "north-western": ("North Western", "Wayamba", "வட மேல்", "வடமேல்", "වයඹ"),
    "sabaragamuwa": ("Sabaragamuwa", "சப்ரகமுவ", "සබරගමුව"),
    "southern": ("Southern", "South", "தென்", "தெற்கு", "දකුණු", "දකුණ"),
    "uva": ("Uva", "ஊவா", "ඌව"),
    "western": ("Western", "West", "மேல்", "බස්නාහිර"),
}

# key: (province, names...)
DISTRICTS: dict[str, tuple[str, ...]] = {
    "ampara": ("eastern", "Ampara", "Amparai", "அம்பாறை", "අම්පාර"),
    "anuradhapura": ("north-central", "Anuradhapura", "Anuradapura", "அனுராதபுரம்", "අනුරාධපුර"),
    "badulla": ("uva", "Badulla", "பதுளை", "බදුල්ල"),
    "batticaloa": ("eastern", "Batticaloa", "Madakalapuwa", "மட்டக்களப்பு", "මඩකලපුව"),
    "colombo": ("western", "Colombo", "Kolamba", "கொழும்பு", "කොළඹ"),
    "galle": ("southern", "Galle", "காலி", "ගාල්ල"),
    "gampaha": ("western", "Gampaha", "கம்பஹா", "ගම්පහ"),
    "hambantota": ("southern", "Hambantota", "Hambanthota", "அம்பாந்தோட்டை", "හම්බන්තොට"),
    "jaffna": ("northern", "Jaffna", "Yalppanam", "Yazhpanam", "Yapanaya", "யாழ்ப்பாணம்", "யாழ்", "යාපනය"),
    "kalutara": ("western", "Kalutara", "Kaluthara", "களுத்துறை", "කළුතර"),
    "kandy": ("central", "Kandy", "Mahanuwara", "கண்டி", "මහනුවර"),
    "kegalle": ("sabaragamuwa", "Kegalle", "Kegalla", "கேகாலை", "කෑගල්ල"),
    "kilinochchi": ("northern", "Kilinochchi", "Killinochchi", "கிளிநொச்சி", "කිලිනොච්චිය"),
    "kurunegala": ("north-western", "Kurunegala", "குருநாகல்", "කුරුණෑගල"),
    "mannar": ("northern", "Mannar", "மன்னார்", "මන්නාරම"),
    "matale": ("central", "Matale", "மாத்தளை", "මාතලේ"),
    "matara": ("southern", "Matara", "மாத்தறை", "මාතර"),
    "monaragala": ("uva", "Monaragala", "Moneragala", "மொனராகலை", "මොණරාගල"),
    "mullaitivu": ("northern", "Mullaitivu", "Mulativu", "Mullativu", "முல்லைத்தீவு", "මුලතිව්"),
    "nuwara-eliya": ("central", "Nuwara Eliya", "Nuwaraeliya", "நுவரெலியா", "නුවරඑළිය"),
    "polonnaruwa": ("north-central", "Polonnaruwa", "Polonnaruva", "பொலன்னறுவை", "පොළොන්නරුව"),
    "puttalam": ("north-western", "Puttalam", "Puttalama", "புத்தளம்", "පුත්තලම"),
    "ratnapura": ("sabaragamuwa", "Ratnapura", "Rathnapura", "இரத்தினபுரி", "රත්නපුර"),
    "trincomalee": ("eastern", "Trincomalee", "Trinco", "திருகோணமலை", "ත්‍රිකුණාමලය"),
    "vavuniya": ("northern", "Vavuniya", "Vavuniyawa", "வவுனியா", "වවුනියාව"),
}


def normalise(name: str) -> str:
    """Case, spacing, punctuation and joiner differences removed; letters (any script) kept."""
    text = unicodedata.normalize("NFC", name or "").casefold()
    text = text.replace("‍", "").replace("‌", "")
    text = re.sub(r"\b(district|province|distict|mavattam|palata)\b", " ", text)
    text = re.sub(r"(மாவட்டம்|மாகாணம்|දිස්ත්රික්කය|පළාත)", " ", text)
    return "".join(ch for ch in text if ch.isalnum() or unicodedata.category(ch).startswith("M"))


def _index(table: dict[str, tuple[str, ...]], skip_first: bool) -> dict[str, str]:
    return {normalise(name): key for key, names in table.items() for name in (names[1:] if skip_first else names)}


_DISTRICT_INDEX = _index(DISTRICTS, True)
_PROVINCE_INDEX = _index(PROVINCES, False)


def district_key(name: str) -> str | None:
    return _DISTRICT_INDEX.get(normalise(name))


def province_key(name: str) -> str | None:
    return _PROVINCE_INDEX.get(normalise(name))


def province_of(district: str) -> str | None:
    entry = DISTRICTS.get(district)
    return entry[0] if entry else None


def districts_named_in(text: str) -> list[str]:
    """Districts written as whole words (or whole comma parts) inside free text."""
    found = []
    parts = re.split(r"[,;/()\n]", text or "")
    words = re.split(r"[,;/()\s]+", text or "")
    pairs = [f"{a} {b}" for a, b in zip(words, words[1:])]
    for candidate in [*parts, *words, *pairs]:
        key = district_key(candidate)
        if key and key not in found:
            found.append(key)
    return found
