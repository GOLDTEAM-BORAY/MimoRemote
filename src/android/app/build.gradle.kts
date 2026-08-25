plugins {
    id("com.android.application")
}

android {
    namespace = "com.boray.lanscreen"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.boray.lanscreen"
        minSdk = 26
        targetSdk = 36
        versionCode = 1
        versionName = "1.0.0"
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }

    sourceSets {
        getByName("main").assets.directories.add(rootProject.file("../../third-party").absolutePath)
    }
}

dependencies {
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    testImplementation("junit:junit:4.13.2")
}
