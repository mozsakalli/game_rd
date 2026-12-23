plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "com.digitoy.client"
    compileSdk = 35

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }

    defaultConfig {
        applicationId = (project.findProperty("dcAppId") as String?) ?: "com.digitoy.client"
        minSdk = 26
        targetSdk = 35
        versionCode = 1
        versionName = "0.1.0"

        ndk {
            abiFilters += listOf("arm64-v8a", "x86_64")
        }

        externalNativeBuild {
            cmake {
                arguments += listOf(
                    "-DANDROID_STL=c++_shared",
                    "-DANDROID_PLATFORM=android-26"
                )
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.getByName("debug")
        }
        debug {
            isDebuggable = true
        }
    }

    externalNativeBuild {
        cmake {
            path = file("../../../CMakeLists.txt")
            version = "3.22.1"
        }
    }

    sourceSets {
        getByName("main") {
            // Bagimsiz proje asset'leri: -PdcAssetsDir=<klasor> (orn. game.pak iceren dist klasoru)
            val customAssets = project.findProperty("dcAssetsDir") as String?
            if (!customAssets.isNullOrBlank()) {
                assets.srcDirs(customAssets)
            }
        }
    }

    androidResources {
        // Ham TTF/OTF font dosyalari APK'ya girmez (telif + boyut); .pak sikistirilmaz (AAsset_getBuffer mmap!)
        ignoreAssetsPattern = "*.ttf:*.otf"
        noCompress += "pak"
    }

    packaging {
        jniLibs {
            useLegacyPackaging = false
        }
    }
}
