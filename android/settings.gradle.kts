// OfficeSight for Android: the employee app (agent), the admin app, and the shared core they use.
// The core and the self-test are plain Kotlin (they also build and run without the Android SDK).
pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}

rootProject.name = "officesight-android"

include(":core", ":selftest", ":signer")

// The two apps need the Android SDK (ANDROID_HOME, or sdk.dir in local.properties).
val sdk = System.getenv("ANDROID_HOME")?.takeIf { it.isNotBlank() } ?: System.getenv("ANDROID_SDK_ROOT")?.takeIf { it.isNotBlank() }
    ?: file("local.properties").takeIf { it.exists() }?.readLines()?.firstOrNull { it.startsWith("sdk.dir=") }?.substringAfter("=")
if (sdk != null && file(sdk).exists()) include(":agent", ":admin")
