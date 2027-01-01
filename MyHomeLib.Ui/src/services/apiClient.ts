import { getApiBase } from "./endpointStore"
import { getCurrentLocale, translate } from "./i18n"

export type DownloadFormat = "fb2" | "epub"
export class EpubError extends Error {}

function getJsonHeaders() {
    return {
        "Content-Type": "application/json",
        "Accept-Language": getCurrentLocale(),
    }
}

export async function fetchInpx(
    magnetUri: string,
    onProgress?: (progress: { downloadedBytes: number; totalBytes: number | null; percent: number | null }) => void,
) {
    const response = await fetch(`${getApiBase()}/api/library/inpx`, {
        method: "POST",
        credentials: "same-origin",
        headers: getJsonHeaders(),
        body: JSON.stringify({ magnetUri }),
    })

    if (!response.ok) {
        const errorText = await response.text()
        throw new Error(errorText || `Request failed with ${response.status}`)
    }

    const totalHeader = response.headers.get("content-length")
    const parsedTotal = totalHeader ? Number.parseInt(totalHeader, 10) : NaN
    const totalBytes = Number.isFinite(parsedTotal) && parsedTotal > 0 ? parsedTotal : null

    if (typeof ReadableStream !== "undefined" && response.body?.getReader) {
        const reader = response.body.getReader()
        const chunks: Uint8Array[] = []
        let downloadedBytes = 0

        while (true) {
            const { done, value } = await reader.read()
            if (done) break
            if (!value) continue

            chunks.push(value)
            downloadedBytes += value.byteLength
            onProgress?.({
                downloadedBytes,
                totalBytes,
                percent: totalBytes ? Math.round((downloadedBytes / totalBytes) * 100) : null,
            })
        }

        const bytes = new Uint8Array(downloadedBytes)
        let offset = 0

        for (const chunk of chunks) {
            bytes.set(chunk, offset)
            offset += chunk.byteLength
        }

        return bytes.buffer
    }

    const bytes = new Uint8Array(await response.arrayBuffer())
    onProgress?.({
        downloadedBytes: bytes.byteLength,
        totalBytes,
        percent: totalBytes ? Math.round((bytes.byteLength / totalBytes) * 100) : null,
    })

    return bytes.buffer
}

export function saveBlob(blob: Blob, fileName: string) {
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement("a")
    anchor.href = url
    anchor.download = fileName
    anchor.style.display = "none"
    document.body.appendChild(anchor)
    anchor.click()
    anchor.remove()
    URL.revokeObjectURL(url)
}

function parseDownloadName(contentDisposition: string | null) {
    if (!contentDisposition) return ""

    const utf8Match = contentDisposition.match(/filename\*=UTF-8''([^;]+)/i)
    if (utf8Match?.[1]) return decodeURIComponent(utf8Match[1])

    const simpleMatch = contentDisposition.match(/filename="?([^";]+)"?/i)
    return simpleMatch?.[1] ?? ""
}

export const apiClient = {
    /**
     * Identity and indexing state of the library this server serves. The SPA no longer asks
     * the user for a magnet URI, so the collection identity has to come from the server.
     */
    async status(signal?: AbortSignal): Promise<{
        collectionTitle: string | null
        collectionVersion: string | null
        totalBooks: number
        ready: boolean
        phase: string
        percent: number
        error: string | null
        indexedAt: string | null
    }> {
        const response = await fetch(`${getApiBase()}/api/status`, {
            signal,
            method: "GET",
            credentials: "same-origin",
            headers: { "Accept-Language": getCurrentLocale() },
        })

        if (!response.ok) throw new Error(`Server status request failed with ${response.status}`)

        return response.json()
    },

    async search(params: URLSearchParams, signal: AbortSignal, extended = false, owner = "") {
        const response = await fetch(`${getApiBase()}/api/${extended ? "shelf/" : ""}search?${params}`, {
            signal,
            headers: owner ? { "X-Shelf": owner } : {},
        })
        if (!response.ok)
            throw Object.assign(new Error(`Search failed with ${response.status}`), { status: response.status })
        return response.json()
    },

    async downloadBook(payload: Record<string, unknown>) {
        const epub = payload.format === "epub"
        const response = payload.uid
            ? await fetch(`${getApiBase()}/download/${encodeURIComponent(String(payload.uid))}${epub ? ".epub" : ""}`, {
                  headers: {
                      ...(payload.owner ? { "X-Shelf": String(payload.owner) } : {}),
                      ...(payload.catalog ? { "X-Catalog": String(payload.catalog) } : {}),
                  },
              })
            : await fetch(`${getApiBase()}/api/library/download`, {
                  method: "POST",
                  credentials: "same-origin",
                  headers: getJsonHeaders(),
                  body: JSON.stringify(payload),
              })

        if (
            epub &&
            (response.status === 422 ||
                (response.ok && response.headers.get("content-type")?.split(";")[0] !== "application/epub+zip"))
        )
            throw new EpubError(translate("error.epubFailed"))
        if (!response.ok) {
            const errorText = await response.text()
            if (response.status === 409 && payload.catalog) window.location.reload()
            throw new Error(errorText || "Failed to download file")
        }

        return {
            blob: await response.blob(),
            fileName: parseDownloadName(response.headers.get("content-disposition")),
        }
    },
}
