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

# 1. Stop WelcomeService; let LivePatch tear down its own mounts, only umount legacy non-LivePatch mounts
am force-stop com.mobis.welcome >/dev/null 2>&1
if ! /system/xbin/nemesis livepatch status 2>/dev/null | grep -q "/system/app/WelcomeGoodbye"; then
    if grep -q "/system/app/WelcomeGoodbye.odex" /proc/mounts 2>/dev/null; then
        umount /system/app/WelcomeGoodbye.odex 2>>"$LOG"
    fi
    if grep -q "/system/app/WelcomeGoodbye.apk" /proc/mounts 2>/dev/null; then
        umount /system/app/WelcomeGoodbye.apk 2>>"$LOG"
    fi
fi
am startservice -n com.mobis.welcome/.WelcomeService >/dev/null 2>&1

# 2. Remove any leftover bootanimation.zip
rm -f /data/local/bootanimation.zip 2>/dev/null

# Write the factory backup to one splash device, only if it differs, then cmp-verify.
restore_splash_dev() {
    dev="$1"
    if [ -z "$dev" ] || [ ! -b "$dev" ]; then
        return 0
    fi
    if cmp "$STOCK_IMG" "$dev" >/dev/null 2>&1; then
        echo "$dev already matches the factory backup; not rewritten" >> "$LOG"
        return 0
    fi
    if ! has_splash_magic "$dev"; then
        echo "[ERROR] $dev failed the splash magic check; not written" >> "$LOG"
        return 1
    fi
    dd if="$STOCK_IMG" of="$dev" bs=65536 >> "$LOG" 2>&1
    sync
    if cmp "$STOCK_IMG" "$dev" >> "$LOG" 2>&1; then
        echo "[OK] Restored and verified factory splash on $dev" >> "$LOG"
        return 0
    fi
    echo "[ERROR] Verify failed after restoring $dev" >> "$LOG"
    return 1
}

# 3. Restore factory stock splash partition (only if writes are enabled, backup is valid, and partition differs)
STOCK_IMG="$BASE/splash_stock.img"
resolve_splash_devs
if [ -e "$BASE/splash_writes_disabled" ] || [ -L "$BASE/splash_writes_disabled" ]; then
    echo "Boot Image writes are disabled; splash partitions left untouched" >> "$LOG"
elif is_valid_splash_file "$STOCK_IMG"; then
    restore_splash_dev "$SPLASH_DEV"
    restore_splash_dev "$SPLASH_MIRROR_DEV"
fi
if is_valid_splash_file "$STOCK_IMG"; then
    # Keep verified splash_stock.img safe in /oem_data just in case
    cp "$STOCK_IMG" /oem_data/boot_themes_splash_stock.img 2>/dev/null
fi

rm -rf "$BASE" 2>/dev/null
sync
exit 0
