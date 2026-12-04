#!/system/bin/sh
export PATH=/data/nemesis/bin:/sbin:/vendor/bin:/system/sbin:/system/bin:/system/xbin
export LD_LIBRARY_PATH=/vendor/lib:/system/lib

BASE="/data/nemesis/boot_themes"
LOG="$BASE/uninstall.log"
echo "=== gen5w.boot.themes preuninstall $(date 2>/dev/null) ===" > "$LOG"

# Skip full wipe if NEMESIS is staging an in-place upgrade of gen5w.boot.themes
for st in /data/nemesis/stage/gen5w.boot.themes* /data/nemesis/tmp/*gen5w.boot.themes*; do
    if [ -e "$st" ]; then
        echo "Upgrade detected ($st), preserving installed themes and active state." >> "$LOG"
        exit 0
    fi
done

SPLASH_DEV=""
SPLASH_MIRROR_DEV=""

resolve_splash_devs() {
    SPLASH_DEV=""
    SPLASH_MIRROR_DEV=""

    for cand in /dev/block/platform/bdm/by-name/splash /dev/block/platform/*/by-name/splash /dev/block/by-name/splash; do
        if [ -b "$cand" ]; then
            SPLASH_DEV="$cand"
            break
        fi
    done

    for cand in /dev/block/platform/bdm/by-name/splash_mirror /dev/block/platform/*/by-name/splash_mirror /dev/block/by-name/splash_mirror; do
        if [ -b "$cand" ]; then
            SPLASH_MIRROR_DEV="$cand"
            break
        fi
    done

    if [ -z "$SPLASH_DEV" ] || [ -z "$SPLASH_MIRROR_DEV" ]; then
        plat="$(getprop ro.board.platform 2>/dev/null)"
        if [ "$plat" = "tcc803x" ]; then
            if [ -z "$SPLASH_DEV" ] && [ -b "/dev/block/mmcblk0p7" ]; then
                SPLASH_DEV="/dev/block/mmcblk0p7"
            fi
            if [ -z "$SPLASH_MIRROR_DEV" ] && [ -b "/dev/block/mmcblk0p20" ]; then
                SPLASH_MIRROR_DEV="/dev/block/mmcblk0p20"
            fi
        fi
    fi
}

has_splash_magic() {
    [ -r "$1" ] || return 1
    tmp_hdr="$BASE/.un_magic.$$"
    rm -f "$tmp_hdr" 2>/dev/null
    dd if="$1" of="$tmp_hdr" bs=512 count=1 2>/dev/null
    if [ ! -s "$tmp_hdr" ]; then
        rm -f "$tmp_hdr" 2>/dev/null
        return 1
    fi
    hdr="$(dd if="$tmp_hdr" bs=6 count=1 2>/dev/null)"
    rm -f "$tmp_hdr" 2>/dev/null
    [ "$hdr" = "splash" ]
    return $?
}

is_valid_splash_file() {
    [ -f "$1" ] || return 1
    tmp_sz="$BASE/.un_sz.$$"
    rm -f "$tmp_sz" 2>/dev/null
    ls -l "$1" 2>/dev/null | while read perms owner group size rest; do
        echo "$size" > "$tmp_sz"
    done
    sz=""
    if [ -f "$tmp_sz" ]; then
        read -r sz < "$tmp_sz"
        rm -f "$tmp_sz"
    fi
    if [ "$sz" != "16777216" ]; then
        return 1
    fi
    has_splash_magic "$1"
    return $?
}

# 1. Stop WelcomeService & unmount any RAM bind-mounts
am force-stop com.mobis.welcome >/dev/null 2>&1
if grep -q "/system/app/WelcomeGoodbye.odex" /proc/mounts 2>/dev/null; then
    umount /system/app/WelcomeGoodbye.odex 2>>"$LOG"
fi
if grep -q "/system/app/WelcomeGoodbye.apk" /proc/mounts 2>/dev/null; then
    umount /system/app/WelcomeGoodbye.apk 2>>"$LOG"
fi
am startservice -n com.mobis.welcome/.WelcomeService >/dev/null 2>&1

# 2. Remove any leftover bootanimation.zip
rm -f /data/local/bootanimation.zip 2>/dev/null

# 3. Restore factory stock splash partition (only if backup AND target partition pass splash magic checks)
STOCK_IMG="$BASE/splash_stock.img"
resolve_splash_devs
if is_valid_splash_file "$STOCK_IMG"; then
    if [ -n "$SPLASH_DEV" ] && [ -b "$SPLASH_DEV" ] && has_splash_magic "$SPLASH_DEV"; then
        dd if="$STOCK_IMG" of="$SPLASH_DEV" bs=65536 >> "$LOG" 2>&1
    fi
    if [ -n "$SPLASH_MIRROR_DEV" ] && [ -b "$SPLASH_MIRROR_DEV" ] && has_splash_magic "$SPLASH_MIRROR_DEV"; then
        dd if="$STOCK_IMG" of="$SPLASH_MIRROR_DEV" bs=65536 >> "$LOG" 2>&1
    fi
    sync
    # Keep verified splash_stock.img safe in /oem_data just in case
    cp "$STOCK_IMG" /oem_data/boot_themes_splash_stock.img 2>/dev/null
fi

rm -rf "$BASE" 2>/dev/null
sync
exit 0
