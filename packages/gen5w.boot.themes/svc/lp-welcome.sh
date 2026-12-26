#!/system/bin/sh
# NEMESIS LivePatch exec engine tool for WelcomeGoodbye.apk & WelcomeGoodbye.odex
# Invoked by LivePatch as: svc/lp-welcome.sh <apk|odex> <in> <out>
# Exit 0 = wrote patched <out>; Exit 10 = pass-through stock (no active custom video/odex).

KIND="$1"
IN_FILE="$2"
OUT_FILE="$3"

ACTIVE_DIR="/data/nemesis/boot_themes/active"
ENABLED_FILE="$ACTIVE_DIR/goodbye_enabled"

if [ ! -f "$ENABLED_FILE" ]; then
    exit 10
fi

val=""
read -r val < "$ENABLED_FILE" 2>/dev/null
if [ "$val" != "1" ]; then
    exit 10
fi

SRC=""
case "$KIND" in
    apk)
        SRC="$ACTIVE_DIR/WelcomeGoodbye_themed.apk"
        ;;
    odex)
        SRC="$ACTIVE_DIR/WelcomeGoodbye_themed.odex"
        ;;
    *)
        echo "lp-welcome: unknown target kind '$KIND'"
        exit 1
        ;;
esac

if [ ! -s "$SRC" ]; then
    exit 10
fi

rm -f "$OUT_FILE" 2>/dev/null
cp "$SRC" "$OUT_FILE"
if [ $? -ne 0 ] || [ ! -s "$OUT_FILE" ]; then
    echo "lp-welcome: failed copying $SRC to $OUT_FILE"
    exit 1
fi
chmod 644 "$OUT_FILE" 2>/dev/null
exit 0
