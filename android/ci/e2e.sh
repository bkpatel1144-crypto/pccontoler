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
pid=$(adb shell pidof $PKG | tr -d '\r')
{ echo "pid $pid"; adb logcat -d -v brief | grep -E "AndroidRuntime|FATAL|officesight|OfficeSight|\( *$pid\)" | tail -200; } > "$OUT/logcat.log"
echo "agent process: ${pid:-not running}"
if [ $rc -ne 0 ]; then tail -60 "$OUT/logcat.log"; fi
exit $rc
