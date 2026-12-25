plugins { kotlin("jvm") version "2.5.0" }

kotlin {
    jvmToolchain(21)
    compilerOptions { jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17 }
}
java { targetCompatibility = JavaVersion.VERSION_17 }

// 排公式的字体各平台读同一份，不另抄。许可要跟着字体一起发。
tasks.processResources {
    from("../../design/fonts") { include("markio-math.woff2", "OFL.txt", "NOTICE.md"); into("markio") }
    // 能接哪几家、能做哪几件事，各平台也读同一份。
    from("../../ai") { include("*.json"); into("markio/ai") }
    // 只留大陆能直接用的几家：gradle … -Pmarkio.cn=true
    if (providers.gradleProperty("markio.cn").orNull == "true") from("../../ai") { include("providers.json"); rename { "cn.json" }; into("markio/ai") }
    // 要登录的几家：地址、权限、登记的编号。
    from("../../sync") { include("services.json"); into("markio/sync") }
}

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
    for (name in listOf("dialect", "ai", "sync", "intake")) inputs.dir(rootProject.file("../$name")).withPathSensitivity(PathSensitivity.RELATIVE)
    // 假的对面在哪里（sync/fake 编出来的），没有就跳过要它的那些。
    inputs.property("fake", providers.environmentVariable("MARKIO_FAKE").orElse(""))
    maxHeapSize = "1g"
}
