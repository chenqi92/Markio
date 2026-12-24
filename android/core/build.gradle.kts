plugins { kotlin("jvm") version "2.5.0" }

kotlin {
    jvmToolchain(21)
    compilerOptions { jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17 }
}
java { targetCompatibility = JavaVersion.VERSION_17 }

// 排公式的字体各平台读同一份，不另抄。许可要跟着字体一起发。
tasks.processResources { from("../../design/fonts") { include("markio-math.woff2", "OFL.txt", "NOTICE.md"); into("markio") } }

dependencies {
    api("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.11.0")
    // 各版安卓自带的 SQLite 新旧不一，搜索要用的功能不一定有，自己带一份。
    implementation("androidx.sqlite:sqlite-bundled:2.7.1")
    // 系统的 HttpURLConnection 发不了 PROPFIND。
    implementation("com.squareup.okhttp3:okhttp:5.5.1")
    testImplementation(kotlin("test"))
    testImplementation("org.json:json:20250517")
}

tasks.test {
    useJUnitPlatform()
    // 只改了用例也要重跑，不然会拿上次的结果说通过。
    inputs.dir(rootProject.file("../dialect")).withPathSensitivity(PathSensitivity.RELATIVE)
    maxHeapSize = "1g"
}
