pluginManagement {
    repositories { google(); mavenCentral(); gradlePluginPortal() }
}
dependencyResolutionManagement {
    repositories { google(); mavenCentral() }
}
rootProject.name = "Markio"
include(":core")
// 没装 Android SDK 的机器上也能编文字引擎和资料库、跑它们的测试。
if (System.getenv("ANDROID_HOME") != null || file("local.properties").exists()) include(":app")
