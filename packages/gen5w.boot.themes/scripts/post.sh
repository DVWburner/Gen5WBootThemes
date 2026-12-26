#!/system/bin/sh
export PATH=/data/nemesis/bin:/sbin:/vendor/bin:/system/sbin:/system/bin:/system/xbin
export LD_LIBRARY_PATH=/vendor/lib:/system/lib

BASE="/data/nemesis/boot_themes"
mkdir -p "$BASE" "$BASE/themes" "$BASE/active" "$BASE/cache" 2>/dev/null
chmod 777 "$BASE" "$BASE/themes" "$BASE/active" "$BASE/cache" 2>/dev/null

LOG="$BASE/install.log"
echo "=== gen5w.boot.themes postinstall $(date 2>/dev/null) ===" > "$LOG"
chmod 666 "$LOG" 2>/dev/null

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

    # Only fall back to legacy hardcoded partition numbers on explicitly identified tcc803x boards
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
    tmp_hdr="$BASE/.magic_chk.$$"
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
    tmp_sz="$BASE/.sp_sz.$$"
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

resolve_splash_devs
echo "Platform: $(getprop ro.board.platform 2>/dev/null) | splash=$SPLASH_DEV | splash_mirror=$SPLASH_MIRROR_DEV" >> "$LOG"

# 1. Preserve pristine factory stock splash backup!
#    Auto-heals if an older v1.0.0 install on tcc897x captured a non-splash partition (e.g. 4 MiB kpanic).
STOCK_DEST="$BASE/splash_stock.img"
if [ -e "$STOCK_DEST" ] && ! is_valid_splash_file "$STOCK_DEST"; then
    echo "[WARN] Existing $STOCK_DEST is invalid (wrong size or missing splash magic) — removing for clean capture" >> "$LOG"
    rm -f "$STOCK_DEST" 2>/dev/null
fi

if ! is_valid_splash_file "$STOCK_DEST"; then
    if is_valid_splash_file "/oem_data/boot_themes_splash_stock.img"; then
        cp "/oem_data/boot_themes_splash_stock.img" "$STOCK_DEST" 2>>"$LOG"
        echo "[OK] Restored stock splash backup from /oem_data" >> "$LOG"
    elif is_valid_splash_file "/data/nemesis/boot_customizer/splash_stock_backup.img"; then
        cp "/data/nemesis/boot_customizer/splash_stock_backup.img" "$STOCK_DEST" 2>>"$LOG"
        echo "[OK] Migrated stock splash backup from boot_customizer" >> "$LOG"
    fi
fi

if ! is_valid_splash_file "$STOCK_DEST"; then
    for d in /mnt/media_rw/usb0 /mnt/media_rw/usb1 /storage/usb0 /storage/usb1 /mnt/usb_storage /storage/usbdisk; do
        if is_valid_splash_file "$d/gen5w-boot-splash/splash_stock_backup.img"; then
            cp "$d/gen5w-boot-splash/splash_stock_backup.img" "$STOCK_DEST" 2>>"$LOG"
            echo "[OK] Copied stock splash backup from $d/gen5w-boot-splash" >> "$LOG"
            break
        elif is_valid_splash_file "$d/BootThemes/splash_stock_backup.img"; then
            cp "$d/BootThemes/splash_stock_backup.img" "$STOCK_DEST" 2>>"$LOG"
            echo "[OK] Copied stock splash backup from $d/BootThemes" >> "$LOG"
            break
        fi
    done
fi

if ! is_valid_splash_file "$STOCK_DEST"; then
    if [ -n "$SPLASH_DEV" ] && [ -b "$SPLASH_DEV" ] && has_splash_magic "$SPLASH_DEV"; then
        STOCK_TMP="$STOCK_DEST.tmp.$$"
        dd if="$SPLASH_DEV" of="$STOCK_TMP" bs=65536 >> "$LOG" 2>&1
        if is_valid_splash_file "$STOCK_TMP"; then
            mv "$STOCK_TMP" "$STOCK_DEST" 2>>"$LOG"
            echo "[OK] Captured live $SPLASH_DEV -> $STOCK_DEST" >> "$LOG"
        else
            rm -f "$STOCK_TMP" 2>/dev/null
            echo "[ERROR] Captured image from $SPLASH_DEV failed 16 MiB + splash magic verification" >> "$LOG"
        fi
    else
        echo "[ERROR] Valid splash block device not found (SPLASH_DEV='$SPLASH_DEV')" >> "$LOG"
    fi
fi
chmod 644 "$STOCK_DEST" 2>/dev/null

# 1b. Optional video-only mode (PR #2): an empty NO_BOOT_IMAGE.txt on the USB stick at install time
#     turns off all splash partition writes. Only set while the partitions match the factory backup.
SPLASH_DISABLED_FLAG="$BASE/splash_writes_disabled"
want_no_splash=0
for d in /mnt/media_rw/usb0 /mnt/media_rw/usb1 /storage/usb0 /storage/usb1 /mnt/usb_storage /storage/usbdisk; do
    if [ -f "$d/NO_BOOT_IMAGE.txt" ] || [ -f "$d/BootThemes/NO_BOOT_IMAGE.txt" ]; then
        want_no_splash=1
        echo "Found NO_BOOT_IMAGE.txt on $d" >> "$LOG"
        break
    fi
done
if [ "$want_no_splash" = "1" ]; then
    splash_is_stock=1
    if is_valid_splash_file "$STOCK_DEST"; then
        if [ -z "$SPLASH_DEV" ] || ! cmp "$STOCK_DEST" "$SPLASH_DEV" >/dev/null 2>&1; then
            splash_is_stock=0
        fi
        if [ -n "$SPLASH_MIRROR_DEV" ] && ! cmp "$STOCK_DEST" "$SPLASH_MIRROR_DEV" >/dev/null 2>&1; then
            splash_is_stock=0
        fi
    fi
    if [ "$splash_is_stock" = "1" ]; then
        # Created as a directory: mkdir never follows a symlink planted in the world-writable $BASE
        mkdir "$SPLASH_DISABLED_FLAG" 2>/dev/null
        echo "[OK] Boot Image writes disabled (video-only mode)" >> "$LOG"
    else
        echo "[WARN] NO_BOOT_IMAGE.txt ignored: a custom Boot Image is active. Restore stock in the app, then turn Boot Image off." >> "$LOG"
    fi
fi

# 2. Save pristine factory WelcomeGoodbye.apk & .odex backups (prefer `nemesis livepatch stock`)
if [ ! -s "$BASE/WelcomeGoodbye_stock.apk" ]; then
    if /system/xbin/nemesis livepatch stock /system/app/WelcomeGoodbye.apk "$BASE/WelcomeGoodbye_stock.apk" >> "$LOG" 2>&1; then
        echo "[OK] Captured stock WelcomeGoodbye.apk via LivePatch" >> "$LOG"
    elif ! grep -q "/system/app/WelcomeGoodbye.apk" /proc/mounts 2>/dev/null && [ -f "/system/app/WelcomeGoodbye.apk" ]; then
        cp /system/app/WelcomeGoodbye.apk "$BASE/WelcomeGoodbye_stock.apk" 2>>"$LOG"
    fi
    chmod 644 "$BASE/WelcomeGoodbye_stock.apk" 2>/dev/null
fi
if [ ! -s "$BASE/WelcomeGoodbye_stock.odex" ]; then
    if /system/xbin/nemesis livepatch stock /system/app/WelcomeGoodbye.odex "$BASE/WelcomeGoodbye_stock.odex" >> "$LOG" 2>&1; then
        echo "[OK] Captured stock WelcomeGoodbye.odex via LivePatch" >> "$LOG"
    elif ! grep -q "/system/app/WelcomeGoodbye.odex" /proc/mounts 2>/dev/null && [ -f "/system/app/WelcomeGoodbye.odex" ]; then
        cp /system/app/WelcomeGoodbye.odex "$BASE/WelcomeGoodbye_stock.odex" 2>>"$LOG"
    fi
    chmod 644 "$BASE/WelcomeGoodbye_stock.odex" 2>/dev/null
fi

# 3. Auto-import any starter `.zip` themes from USB `BootThemes/` folder into `$BASE/import_queue/`
mkdir -p "$BASE/import_queue" 2>/dev/null
chmod 777 "$BASE/import_queue" 2>/dev/null
for d in /mnt/media_rw/usb0 /mnt/media_rw/usb1 /storage/usb0 /storage/usb1; do
    if [ -d "$d/BootThemes" ]; then
        for z in "$d/BootThemes"/*.zip; do
            if [ -f "$z" ]; then
                cp "$z" "$BASE/import_queue/" 2>>"$LOG"
            fi
        done
        chmod 666 "$BASE/import_queue"/*.zip 2>/dev/null
        break
    fi
done

sync
exit 0
