#!/usr/bin/env bash
# End-to-end test of the employee app on an Android emulator (run by .github/workflows/android.yml from the android folder).
# Grants what an employee would turn on by hand, sets the app up with the debug-only CI hook, then runs the
# admin-side self-test (the same checks as against the Windows, Mac and pretend-phone agents) over adb forward.
set -u
PKG=app.officesight.agent
PW=ci-office-pass
OUT=$RUNNER_TEMP

adb install -r -g agent/build/outputs/apk/debug/agent-debug.apk || exit 1
adb install -r -g admin/build/outputs/apk/debug/admin-debug.apk || exit 1

# What the employee turns on in the app's setup list.
adb shell appops set $PKG PROJECT_MEDIA allow
adb shell appops set $PKG GET_USAGE_STATS allow
adb shell appops set --uid $PKG MANAGE_EXTERNAL_STORAGE allow
adb shell settings put secure enabled_accessibility_services $PKG/$PKG.ControlService
adb shell settings put secure accessibility_enabled 1
adb shell dumpsys deviceidle whitelist +$PKG

# A file the employee shared with the office, for the "collect" check.
adb shell 'mkdir -p "/sdcard/Download/OfficeSight/Send to Admin" && echo "hello from the phone" > "/sdcard/Download/OfficeSight/Send to Admin/note.txt"'

adb logcat -c
adb shell am start -W -n $PKG/.MainActivity --es ci_password $PW --es ci_admin 10.0.2.2:47952 --ez ci_view true
sleep 20
adb shell dumpsys activity services $PKG | grep -E "ServiceRecord|isForeground|foregroundServiceType" | head -10
adb shell dumpsys accessibility | grep -i officesight | head -5

adb forward tcp:47810 tcp:47810
java -cp "selftest/build/install/officesight-selftest/lib/*" app.officesight.selftest.MainKt \
  selftest 127.0.0.1 47810 47811 $PW --platform android --files \
  --hub-port 47952 --hub-host 10.0.2.2 --outbox-file note.txt --no-discovery --need-picture 2>&1 | tee "$OUT/e2e.log"
rc=${PIPESTATUS[0]}
adb exec-out screencap -p > "$OUT/e2e-screen.png" || true

RULE="java -cp selftest/build/install/officesight-selftest/lib/* app.officesight.selftest.MainKt rule 127.0.0.1 47810 $PW"
resumed() { adb shell dumpsys activity activities | grep -E "topResumedActivity|mResumedActivity" | head -1 | tr -d '\r'; }
pass() { echo "PASS  $1" | tee -a "$OUT/e2e.log"; }
fail() { echo "FAIL  $1" | tee -a "$OUT/e2e.log"; rc=1; }

# ---- Rules: a blocked app is closed on the phone and the admin gets an alert ----
set -f
$RULE clear > /dev/null; $RULE expect-alert zzz-clear-old > /dev/null 2>&1   # reading alerts empties the list
$RULE block-app com.android.settings || fail "could not set the app rule"
sleep 2
adb shell am start -W -a android.settings.SETTINGS > /dev/null
sleep 8
now=$(resumed)
if echo "$now" | grep -q "com.android.settings"; then fail "blocked app stayed open: $now"; else pass "Blocked app is closed on the phone (now in front: ${now##* u0 })"; fi
if $RULE expect-alert "settings" | tee -a "$OUT/e2e.log" | grep -q PASS; then :; else rc=1; fi
adb exec-out screencap -p > "$OUT/e2e-blocked.png" || true
$RULE clear > /dev/null
sleep 2
adb shell am start -W -a android.settings.SETTINGS > /dev/null; sleep 4
if resumed | grep -q "com.android.settings"; then pass "App opens again after the rule is removed"; else fail "app still closed after the rule was removed: $(resumed)"; fi
adb shell input keyevent KEYCODE_HOME

# ---- Rules: a blocked website (only if this emulator image has Chrome) ----
if adb shell pm path com.android.chrome | grep -q package; then
  adb shell 'echo "_ --disable-fre --no-default-browser-check --no-first-run" > /data/local/tmp/chrome-command-line'
  adb shell am set-debug-app --persistent com.android.chrome > /dev/null 2>&1
  $RULE block-site example.com > /dev/null
  adb shell am start -W -a android.intent.action.VIEW -d https://example.com/ -p com.android.chrome > /dev/null
  sleep 15
  adb exec-out screencap -p > "$OUT/e2e-site.png" || true
  if $RULE expect-alert "example.com" | tee -a "$OUT/e2e.log" | grep -q PASS; then pass "Blocked website is left in Chrome"; else fail "blocked website was not left in Chrome (now in front: $(resumed))"; fi
  $RULE clear > /dev/null
  adb shell input keyevent KEYCODE_HOME
else
  echo "SKIP  Blocked website: this emulator image has no Chrome" | tee -a "$OUT/e2e.log"
fi
set +f

# ---- The Android admin app: password, add the phone by address, picture, live screen ----
adb logcat -c
adb shell am start -W -n app.officesight.admin/.AdminActivity --es ci_password $PW --es ci_add 127.0.0.1:47810 > /dev/null
for i in $(seq 1 60); do adb logcat -d -s OfficeSightCI:I | grep -qE "admin frame|admin FAIL" && break; sleep 1; done
sleep 8
adb logcat -d -s OfficeSightCI:I | grep "admin" | tee "$OUT/admin.log"
adb exec-out screencap -p > "$OUT/e2e-admin.png" || true
adb shell uiautomator dump /sdcard/ui.xml > /dev/null 2>&1; adb shell cat /sdcard/ui.xml > "$OUT/admin-ui.xml" 2>/dev/null
if grep -q "admin online:.*platform=android" "$OUT/admin.log"; then pass "Admin app finds the phone by address ($(grep -o 'admin online: [^ ]*' "$OUT/admin.log" | head -1))"; else fail "admin app did not connect"; fi
if grep -qE "admin frame: [0-9]+x[0-9]+ [1-9][0-9]+ bytes" "$OUT/admin.log"; then pass "Admin app gets a screen picture ($(grep -o 'admin frame: .*' "$OUT/admin.log" | head -1))"; else fail "admin app got no picture"; fi
name=$(grep -o "admin online: [^ ]*" "$OUT/admin.log" | head -1 | cut -d" " -f3)
if resumed | grep -q "app.officesight.admin" && [ -n "$name" ] && grep -qF "$name" "$OUT/admin-ui.xml"; then pass "Admin app shows the live screen of $name"; else fail "admin live screen not shown (in front: $(resumed); name $name)"; fi

pid=$(adb shell pidof $PKG | tr -d '\r')
apid=$(adb shell pidof app.officesight.admin | tr -d '\r')
{ echo "pid $pid admin $apid"; adb logcat -d -v brief | grep -E "AndroidRuntime|FATAL|officesight|OfficeSight|\( *$pid\)|\( *$apid\)" | tail -200; } > "$OUT/logcat.log"
echo "agent process: ${pid:-not running}; admin process: ${apid:-not running}"
[ -n "$pid" ] || fail "employee app is not running at the end"
[ -n "$apid" ] || fail "admin app is not running at the end"

# All results as one notice, readable on the run page without signing in.
msg=$(grep -E "^(PASS|FAIL|SKIP|ALL)" "$OUT/e2e.log" | sed -e 's/%/%25/g' -e 's/\r//g' | awk '{printf "%s%%0A", $0}')
echo "::notice title=Emulator results::$msg"
if [ $rc -ne 0 ]; then tail -60 "$OUT/logcat.log"; fi
exit $rc
