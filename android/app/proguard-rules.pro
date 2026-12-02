# Release builds are shrunk with R8 (isMinifyEnabled). The rules below keep what is reached by name at run time.

# BouncyCastle looks up its algorithms and providers by class name.
-keep class org.bouncycastle.** { *; }
-dontwarn org.bouncycastle.**

# The TLS client-certificate signer: Chromium reaches it through the Java security providers.
-keep class com.peregond.supercelik.CardPrivateKey { *; }
-keep class com.peregond.supercelik.CardSignatureSpi { *; }
-keep class com.peregond.supercelik.CardKeyProvider { *; }

# Readable stack traces in diagnostics: keep file names and line numbers.
-keepattributes SourceFile,LineNumberTable
