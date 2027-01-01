plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "io.github.ibex226.voicetype"
    compileSdk = 35

    defaultConfig {
        applicationId = "io.github.ibex226.voicetype"
        minSdk = 26
        targetSdk = 35
        versionCode = 46
        versionName = "0.46"
    }
    buildTypes {
        release {
            isMinifyEnabled = false
            // Sideload build, signed with the debug key. Replace with a real keystore for Google Play.
            signingConfig = signingConfigs.getByName("debug")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
    // BuildConfig.VERSION_NAME: версия уходит на сервер с каждой диктовкой,
    // чтобы в кабинете было видно, какая сборка у человека.
    buildFeatures { buildConfig = true }
}

dependencies {
    // Правила вставки текста проверяются на обычной машине: ./gradlew test
    testImplementation("junit:junit:4.13.2")
    implementation("androidx.core:core-ktx:1.15.0")
    implementation("androidx.appcompat:appcompat:1.7.0")
    implementation("com.google.android.material:material:1.12.0")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
}
