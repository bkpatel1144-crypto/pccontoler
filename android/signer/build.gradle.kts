// Signs the release APKs on the office computer with the office's own key (android/keys, never in git).
plugins {
    kotlin("jvm")
    application
}

java { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
kotlin { compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }

dependencies {
    implementation("com.android.tools.build:apksig:8.7.3")
}

application { mainClass.set("app.officesight.signer.MainKt") }
