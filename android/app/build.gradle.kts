plugins {
    id("com.android.application") version "9.5.3"
    id("org.jetbrains.kotlin.plugin.compose") version "2.5.0"
}

android {
    namespace = "com.welape.markio"
    compileSdk = 37

    defaultConfig {
        applicationId = "com.welape.markio"
        minSdk = 26
        targetSdk = 37
        versionCode = 1
        versionName = "2.0.0"
    }

    // 主题和封面各平台读同一份，不另抄。
    sourceSets["main"].assets.srcDir(layout.buildDirectory.dir("design"))

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
        }
    }
    buildFeatures { compose = true }
    // 测试在电脑上跑真的安卓框架，不用接手机。
    testOptions { unitTests.isIncludeAndroidResources = true }
}

val design by tasks.registering(Copy::class) {
    from("../../design") { include("themes/*.json", "covers.json", "diagrams/*") }
    // 导出的网页和发布出去的用同一份样式。
    from("../../server/internal/web/static") { include("doc.css"); into("web") }
    into(layout.buildDirectory.dir("design"))
}
tasks.named("preBuild") { dependsOn(design) }

dependencies {
    implementation(project(":core"))
    implementation(platform("androidx.compose:compose-bom:2026.12.00"))
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.activity:activity-compose:1.13.1")
    implementation("androidx.core:core-ktx:1.20.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.11.0")
    testImplementation("org.robolectric:robolectric:4.18.1")
    testImplementation("junit:junit:4.13.2")
    testImplementation(kotlin("test-junit"))
}
