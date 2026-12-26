#!/system/bin/sh
# Boot Themes Root Service & Direct Command Helper (NEMESIS service.0, uid=root, mode=restart)
# Strictly Android 4.4.2 KitKat mksh + toolbox compatible (NO sed/awk/tr/head/tail/wc/cut/find/xargs/printf/[[).

export PATH=/data/nemesis/bin:/sbin:/vendor/bin:/system/sbin:/system/bin:/system/xbin
export LD_LIBRARY_PATH=/vendor/lib:/system/lib

BASE="/data/nemesis/boot_themes"
ACTIVE_DIR="$BASE/active"
LOG="$BASE/helper.log"

TARGET_APK="/system/app/WelcomeGoodbye.apk"
TARGET_ODEX="/system/app/WelcomeGoodbye.odex"

ACTIVE_APK="$ACTIVE_DIR/WelcomeGoodbye_themed.apk"
ACTIVE_ODEX="$ACTIVE_DIR/WelcomeGoodbye_themed.odex"
ACTIVE_VIDEO_ENABLED="$ACTIVE_DIR/goodbye_enabled"
CANDIDATE_SPLASH="$ACTIVE_DIR/splash_candidate.img"
STOCK_SPLASH="$BASE/splash_stock.img"
# When anything exists at this path, the helper never writes the splash partitions (video-only mode).
# Created as a directory so mkdir/rmdir never follow a symlink planted in world-writable $BASE.
SPLASH_DISABLED_FLAG="$BASE/splash_writes_disabled"

SPLASH_DEV=""
SPLASH_MIRROR_DEV=""

mkdir -p "$BASE" "$BASE/themes" "$ACTIVE_DIR" "$BASE/cache" "$BASE/import_queue" 2>/dev/null
chmod 777 "$BASE" "$BASE/themes" "$ACTIVE_DIR" "$BASE/cache" "$BASE/import_queue" 2>/dev/null

log_msg() {
    echo "[$(date 2>/dev/null)] $1" >> "$LOG" 2>/dev/null
    chmod 666 "$LOG" 2>/dev/null
}

resolve_splash_devs() {
    SPLASH_DEV=""
    SPLASH_MIRROR_DEV=""

    # 1. Prefer Android platform by-name symlinks (works across tcc803x, tcc897x, and other Gen5W boards)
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

    # 2. Only fall back to legacy hardcoded partition numbers on explicitly identified tcc803x boards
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

splash_writes_disabled() {
    [ -e "$SPLASH_DISABLED_FLAG" ] || [ -L "$SPLASH_DISABLED_FLAG" ]
}

# Succeeds only if every resolved splash device already holds exactly the bytes of $1.
# Call resolve_splash_devs first.
splash_devs_match_file() {
    src="$1"
    if [ -z "$SPLASH_DEV" ] || [ ! -b "$SPLASH_DEV" ]; then
        return 1
    fi
    cmp "$src" "$SPLASH_DEV" >/dev/null 2>&1 || return 1
    if [ -n "$SPLASH_MIRROR_DEV" ]; then
        cmp "$src" "$SPLASH_MIRROR_DEV" >/dev/null 2>&1 || return 1
    fi
    return 0
}

is_mounted() {
    grep -q "$1" /proc/mounts 2>/dev/null
    return $?
}

kill_welcome() {
    am force-stop com.mobis.welcome >/dev/null 2>&1
    ps | while read user pid ppid vsize rss wchan pc state name extra; do
        case "$name" in
            *com.mobis.welcome*)
                kill -9 "$pid" 2>/dev/null
                ;;
        esac
    done
}

restart_welcome_if_booted() {
    boot_ok="$(getprop sys.boot_completed 2>/dev/null)"
    if [ "$boot_ok" = "1" ]; then
        am startservice -n com.mobis.welcome/.WelcomeService >/dev/null 2>&1
    fi
}

unmount_welcome() {
    if is_mounted "$TARGET_ODEX" || is_mounted "$TARGET_APK"; then
        kill_welcome
        if is_mounted "$TARGET_ODEX"; then
            umount "$TARGET_ODEX" 2>>"$LOG"
        fi
        if is_mounted "$TARGET_APK"; then
            umount "$TARGET_APK" 2>>"$LOG"
        fi
        log_msg "Unmounted custom WelcomeGoodbye overlay"
        restart_welcome_if_booted
    fi
}

mount_welcome_active() {
    if [ ! -f "$ACTIVE_VIDEO_ENABLED" ]; then
        unmount_welcome
        return 0
    fi
    val=""
    read -r val < "$ACTIVE_VIDEO_ENABLED" 2>/dev/null
    if [ "$val" != "1" ]; then
        unmount_welcome
        return 0
    fi

    # Check if WelcomeService already started before our bind-mount
    was_up=0
    tmp_wup="$BASE/.w_up.$$"
    rm -f "$tmp_wup" 2>/dev/null
    ps | while read user pid ppid vsize rss wchan pc state name extra; do
        case "$name" in
            *com.mobis.welcome*)
                echo "1" > "$tmp_wup"
                ;;
        esac
    done
    if [ -f "$tmp_wup" ]; then
        was_up=1
        rm -f "$tmp_wup"
    fi

    changed=0
    if [ -s "$ACTIVE_APK" ] && [ -f "$TARGET_APK" ]; then
        chown 0.0 "$ACTIVE_APK" 2>/dev/null || chown root:root "$ACTIVE_APK" 2>/dev/null
        chmod 644 "$ACTIVE_APK" 2>/dev/null
        if ! is_mounted "$TARGET_APK"; then
            if [ "$was_up" = "1" ]; then
                kill_welcome
            fi
            mount -o bind "$ACTIVE_APK" "$TARGET_APK" 2>>"$LOG"
            chmod 644 "$TARGET_APK" 2>/dev/null
            changed=1
            log_msg "Bound $ACTIVE_APK -> $TARGET_APK"
        fi
    fi

    if [ -s "$ACTIVE_ODEX" ] && [ -f "$TARGET_ODEX" ]; then
        chown 0.0 "$ACTIVE_ODEX" 2>/dev/null || chown root:root "$ACTIVE_ODEX" 2>/dev/null
        chmod 644 "$ACTIVE_ODEX" 2>/dev/null
        if ! is_mounted "$TARGET_ODEX"; then
            if [ "$was_up" = "1" ] && [ "$changed" = "0" ]; then
                kill_welcome
            fi
            mount -o bind "$ACTIVE_ODEX" "$TARGET_ODEX" 2>>"$LOG"
            chmod 644 "$TARGET_ODEX" 2>/dev/null
            changed=1
            log_msg "Bound $ACTIVE_ODEX -> $TARGET_ODEX"
        fi
    fi

    if [ "$changed" = "1" ]; then
        restart_welcome_if_booted
    fi
    return 0
}

ensure_stock_captures() {
    resolve_splash_devs

    if [ -e "$STOCK_SPLASH" ] && ! is_valid_splash_file "$STOCK_SPLASH"; then
        log_msg "WARN: Removing invalid stock splash backup ($STOCK_SPLASH) for clean re-capture"
        rm -f "$STOCK_SPLASH" 2>/dev/null
    fi

    if ! is_valid_splash_file "$STOCK_SPLASH"; then
        if is_valid_splash_file "/oem_data/boot_themes_splash_stock.img"; then
            cp "/oem_data/boot_themes_splash_stock.img" "$STOCK_SPLASH" 2>/dev/null
        elif [ -n "$SPLASH_DEV" ] && [ -b "$SPLASH_DEV" ] && has_splash_magic "$SPLASH_DEV"; then
            stock_tmp="$STOCK_SPLASH.tmp.$$"
            dd if="$SPLASH_DEV" of="$stock_tmp" bs=65536 >> "$LOG" 2>&1
            if is_valid_splash_file "$stock_tmp"; then
                mv "$stock_tmp" "$STOCK_SPLASH" 2>>"$LOG"
                log_msg "[OK] Captured factory splash from $SPLASH_DEV -> $STOCK_SPLASH"
            else
                rm -f "$stock_tmp" 2>/dev/null
                log_msg "ERROR: Capture from $SPLASH_DEV failed 16 MiB + splash magic check"
            fi
        else
            log_msg "ERROR: Could not locate valid splash partition (platform=$(getprop ro.board.platform 2>/dev/null))"
        fi
        chmod 644 "$STOCK_SPLASH" 2>/dev/null
    fi

    if [ ! -s "$BASE/WelcomeGoodbye_stock.apk" ]; then
        if /system/xbin/nemesis livepatch stock "$TARGET_APK" "$BASE/WelcomeGoodbye_stock.apk" >> "$LOG" 2>&1; then
            log_msg "[OK] Captured stock WelcomeGoodbye.apk via LivePatch"
        elif ! is_mounted "$TARGET_APK" && [ -f "$TARGET_APK" ]; then
            cp "$TARGET_APK" "$BASE/WelcomeGoodbye_stock.apk" 2>/dev/null
        fi
        chmod 644 "$BASE/WelcomeGoodbye_stock.apk" 2>/dev/null
    fi
    if [ ! -s "$BASE/WelcomeGoodbye_stock.odex" ]; then
        if /system/xbin/nemesis livepatch stock "$TARGET_ODEX" "$BASE/WelcomeGoodbye_stock.odex" >> "$LOG" 2>&1; then
            log_msg "[OK] Captured stock WelcomeGoodbye.odex via LivePatch"
        elif ! is_mounted "$TARGET_ODEX" && [ -f "$TARGET_ODEX" ]; then
            cp "$TARGET_ODEX" "$BASE/WelcomeGoodbye_stock.odex" 2>/dev/null
        fi
        chmod 644 "$BASE/WelcomeGoodbye_stock.odex" 2>/dev/null
    fi
}

has_livepatch() {
    /system/xbin/nemesis livepatch status >/dev/null 2>&1
    return $?
}

sync_welcome_livepatch() {
    if has_livepatch; then
        /system/xbin/nemesis livepatch repair gen5w.boot.themes >> "$LOG" 2>&1
        rc=$?
        if [ "$rc" = "0" ]; then
            log_msg "[OK] Synced WelcomeGoodbye via NEMESIS LivePatch"
            restart_welcome_if_booted
            return 0
        fi
        log_msg "ERROR: nemesis livepatch repair gen5w.boot.themes failed (rc=$rc)"
        echo "ERROR: LivePatch repair failed (rc=$rc)"
        return 1
    fi
    # Fallback only if LivePatch is unavailable on older NEMESIS
    unmount_welcome
    mount_welcome_active
    return 0
}

flash_splash_file() {
    src="$1"
    label="$2"
    if splash_writes_disabled; then
        log_msg "Refusing to flash $label: Boot Image writes are disabled ($SPLASH_DISABLED_FLAG)"
        echo "ERROR: Boot Image writes are disabled"
        return 1
    fi
    if [ ! -r "$src" ]; then
        log_msg "ERROR: Splash image not found: $src"
        echo "ERROR: Splash image not found: $src"
        return 1
    fi
    if ! is_valid_splash_file "$src"; then
        log_msg "ERROR: Invalid splash image (must be 16777216 bytes with splash magic): $src"
        echo "ERROR: Invalid splash image size or header"
        return 1
    fi

    resolve_splash_devs
    if [ -z "$SPLASH_DEV" ] || [ ! -b "$SPLASH_DEV" ]; then
        log_msg "ERROR: Splash partition not found (platform=$(getprop ro.board.platform 2>/dev/null))"
        echo "ERROR: Splash partition not found"
        return 1
    fi

    # Hard safety guard: verify target block device(s) genuinely contain a splash header before ANY write!
    if ! has_splash_magic "$SPLASH_DEV"; then
        log_msg "ERROR: Refusing to flash $SPLASH_DEV — target does not start with 'splash' magic!"
        echo "ERROR: Target splash partition failed safety header check"
        return 1
    fi
    if [ -n "$SPLASH_MIRROR_DEV" ]; then
        if [ ! -b "$SPLASH_MIRROR_DEV" ] || ! has_splash_magic "$SPLASH_MIRROR_DEV"; then
            log_msg "ERROR: Refusing to flash $SPLASH_MIRROR_DEV — mirror target failed 'splash' magic check!"
            echo "ERROR: Target splash_mirror partition failed safety header check"
            return 1
        fi
    fi

    # Ensure valid stock backup exists before flashing anything
    ensure_stock_captures
    if ! is_valid_splash_file "$STOCK_SPLASH"; then
        log_msg "ERROR: Aborting flash because valid factory splash backup could not be verified"
        echo "ERROR: Factory splash backup verification failed"
        return 1
    fi

    dd if="$src" of="$SPLASH_DEV" bs=65536 >> "$LOG" 2>&1
    rc_main=$?
    rc_mir=0
    if [ -n "$SPLASH_MIRROR_DEV" ]; then
        dd if="$src" of="$SPLASH_MIRROR_DEV" bs=65536 >> "$LOG" 2>&1
        rc_mir=$?
    fi
    sync

    cmp "$src" "$SPLASH_DEV" >> "$LOG" 2>&1
    c_main=$?
    c_mir=0
    if [ -n "$SPLASH_MIRROR_DEV" ]; then
        cmp "$src" "$SPLASH_MIRROR_DEV" >> "$LOG" 2>&1
        c_mir=$?
    fi

    if [ "$rc_main" = "0" ] && [ "$rc_mir" = "0" ] && [ "$c_main" = "0" ] && [ "$c_mir" = "0" ]; then
        log_msg "[OK] Flashed & cmp-verified $label to $SPLASH_DEV & $SPLASH_MIRROR_DEV"
        echo "OK"
        return 0
    fi
    log_msg "ERROR: Flash/verify mismatch (dd=$rc_main/$rc_mir cmp=$c_main/$c_mir devs=$SPLASH_DEV,$SPLASH_MIRROR_DEV)"
    echo "ERROR: Flash verification failed"
    return 1
}

# Put the factory splash back, only writing if the partitions actually differ from it.
restore_stock_splash() {
    label="$1"
    if splash_writes_disabled; then
        log_msg "Boot Image writes are disabled; splash partitions left untouched ($label)"
        echo "OK"
        return 0
    fi
    if ! is_valid_splash_file "$STOCK_SPLASH"; then
        log_msg "ERROR: No valid factory splash backup at $STOCK_SPLASH; nothing to restore"
        echo "ERROR: Factory splash backup missing or invalid"
        return 1
    fi
    resolve_splash_devs
    if splash_devs_match_file "$STOCK_SPLASH"; then
        log_msg "Splash partitions already match the factory backup; no write needed ($label)"
        echo "OK"
        return 0
    fi
    flash_splash_file "$STOCK_SPLASH" "$label"
    return $?
}

disable_splash_writes() {
    ensure_stock_captures
    if is_valid_splash_file "$STOCK_SPLASH" && ! splash_devs_match_file "$STOCK_SPLASH"; then
        log_msg "Refusing to disable Boot Image writes: splash partitions differ from the factory backup"
        echo "ERROR: A custom Boot Image is active. Restore the stock Boot Image first."
        return 1
    fi
    mkdir "$SPLASH_DISABLED_FLAG" 2>/dev/null
    if ! splash_writes_disabled; then
        log_msg "ERROR: Could not create $SPLASH_DISABLED_FLAG"
        echo "ERROR: Could not save the setting"
        return 1
    fi
    log_msg "Boot Image writes disabled"
    echo "OK"
    return 0
}

enable_splash_writes() {
    rmdir "$SPLASH_DISABLED_FLAG" 2>/dev/null
    rm -f "$SPLASH_DISABLED_FLAG" 2>/dev/null
    if splash_writes_disabled; then
        log_msg "ERROR: Could not remove $SPLASH_DISABLED_FLAG"
        echo "ERROR: Could not save the setting"
        return 1
    fi
    log_msg "Boot Image writes enabled"
    echo "OK"
    return 0
}

# Handle direct CLI invocations from the Boot Themes app via `/system/xbin/nemesis root -c "sh ... <CMD>"`
CMD="$1"
case "$CMD" in
    ENSURE_BACKUPS)
        ensure_stock_captures
        echo "OK"
        exit 0
        ;;
    FLASH_CANDIDATE_SPLASH)
        flash_splash_file "$CANDIDATE_SPLASH" "Custom Boot Image"
        exit $?
        ;;
    RESTORE_STOCK_SPLASH)
        restore_stock_splash "Factory Stock Boot Image"
        exit $?
        ;;
    DISABLE_SPLASH_WRITES)
        disable_splash_writes
        exit $?
        ;;
    ENABLE_SPLASH_WRITES)
        enable_splash_writes
        exit $?
        ;;
    APPLY_GOODBYE)
        sync_welcome_livepatch
        rc=$?
        if [ "$rc" = "0" ]; then
            echo "OK"
        fi
        exit $rc
        ;;
    RESTORE_STOCK_GOODBYE)
        echo "0" > "$ACTIVE_VIDEO_ENABLED"
        chmod 666 "$ACTIVE_VIDEO_ENABLED" 2>/dev/null
        rm -f "$ACTIVE_APK" "$ACTIVE_ODEX" 2>/dev/null
        sync_welcome_livepatch
        rc=$?
        if [ "$rc" = "0" ]; then
            echo "OK"
        fi
        exit $rc
        ;;
    RESTORE_ALL_STOCK)
        echo "0" > "$ACTIVE_VIDEO_ENABLED"
        chmod 666 "$ACTIVE_VIDEO_ENABLED" 2>/dev/null
        rm -f "$ACTIVE_APK" "$ACTIVE_ODEX" "$ACTIVE_DIR/boot_theme_id" "$ACTIVE_DIR/goodbye_theme_id" 2>/dev/null
        sync_welcome_livepatch
        restore_stock_splash "Factory Stock Boot Image"
        exit $?
        ;;
    SCAN_USB)
        # Copy any `.zip` files found in USB `/BootThemes/*.zip` into `$BASE/import_queue/` where the app can unpack them
        count=0
        for d in /mnt/media_rw/usb0 /mnt/media_rw/usb1 /storage/usb0 /storage/usb1 /mnt/usb_storage /storage/usbdisk; do
            if [ -d "$d/BootThemes" ]; then
                for z in "$d/BootThemes"/*.zip; do
                    if [ -f "$z" ]; then
                        cp "$z" "$BASE/import_queue/" 2>/dev/null && count=$((count + 1))
                    fi
                done
                chmod 666 "$BASE/import_queue"/*.zip 2>/dev/null
                break
            fi
        done
        echo "FOUND:$count"
        exit 0
        ;;
esac

# Daemon mode (`mode=restart` at boot):
read -r up_sec rest < /proc/uptime 2>/dev/null
case "$up_sec" in
    [0-9].*|[1-5][0-9].*)
        echo "=== Boot Themes Helper Boot Start (uptime=${up_sec}s) ===" > "$LOG" 2>/dev/null
        chmod 666 "$LOG" 2>/dev/null
        ;;
esac

ensure_stock_captures

# Clean up any legacy bootanimation.zip & keep legacy boot_customizer helper idle
if [ -f "/data/local/bootanimation.zip" ]; then
    rm -f /data/local/bootanimation.zip 2>/dev/null
fi
if [ -d "/data/nemesis/boot_customizer" ]; then
    echo "1" > /data/nemesis/boot_customizer/restored_flag 2>/dev/null
fi

# When LivePatch is present, LivePatch owns the WelcomeGoodbye mounts before zygote starts!
# Only run manual bind-mount fallback if LivePatch is absent.
if ! has_livepatch; then
    mount_welcome_active
fi

# Watch for USB emergency kill-switch (`RESTORE_STOCK.txt` or `RESTORE_BOOT_THEMES.txt`)
check_usb_killswitch() {
    for d in /storage/usb0 /storage/usb1 /mnt/media_rw/usb0 /mnt/media_rw/usb1; do
        for rf in "$d/RESTORE_STOCK" "$d/RESTORE_STOCK.txt" "$d/RESTORE_BOOT_THEMES.txt" "$d/BootThemes/RESTORE_STOCK.txt"; do
            if [ -f "$rf" ]; then
                echo "$d"
                return 0
            fi
        done
    done
    return 1
}

while true; do
    usb_hit="$(check_usb_killswitch)"
    if [ -n "$usb_hit" ]; then
        log_msg "USB RESTORE_STOCK kill-switch detected on $usb_hit! Restoring stock..."
        echo "0" > "$ACTIVE_VIDEO_ENABLED"
        chmod 666 "$ACTIVE_VIDEO_ENABLED" 2>/dev/null
        rm -f "$ACTIVE_APK" "$ACTIVE_ODEX" "$ACTIVE_DIR/boot_theme_id" "$ACTIVE_DIR/goodbye_theme_id" 2>/dev/null
        sync_welcome_livepatch >/dev/null 2>&1
        if is_valid_splash_file "$STOCK_SPLASH"; then
            restore_stock_splash "Factory Stock Boot Image (USB Kill-Switch)" >/dev/null 2>&1
        fi
        if [ -w "$usb_hit" ]; then
            echo "Restored stock Boot Image & Goodbye Video at $(date 2>/dev/null)" > "$usb_hit/BOOT_THEMES_RESTORED.txt" 2>/dev/null
            sync
        fi
        while [ -n "$(check_usb_killswitch)" ]; do
            sleep 10
        done
    else
        if ! has_livepatch; then
            mount_welcome_active
        fi
    fi
    sleep 10
done
