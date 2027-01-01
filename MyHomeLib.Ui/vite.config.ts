import vue from "@vitejs/plugin-vue"
import { defineConfig } from "vite"
import { viteSingleFile } from "vite-plugin-singlefile"

// Inline everything — ensures all assets end up in a single index.html
const INLINE_ALL_ASSETS = 100_000_000 // 100 MB upper bound

export default defineConfig({
    plugins: [vue(), viteSingleFile()],
    server: {
        host: true,
        port: 5175,
        proxy: {
            "^/(api|download|m)(/|$)": {
                target: "http://127.0.0.1:5080",
                changeOrigin: true,
            },
        },
    },
    build: {
        target: "esnext",
        cssCodeSplit: false,
        assetsInlineLimit: INLINE_ALL_ASSETS,
        rollupOptions: {
            output: {
                manualChunks: undefined,
                inlineDynamicImports: true,
            },
        },
    },
    optimizeDeps: ["minisearch", "fflate"],
    test: {
        environment: "node",
    },
})
