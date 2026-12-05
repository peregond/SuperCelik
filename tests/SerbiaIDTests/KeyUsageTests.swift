import XCTest
@testable import SerbiaID

/// Synthetic self-signed certificates (throwaway keys), one with Non-Repudiation and one without.
final class KeyUsageTests: XCTestCase {
    private let signing = "MIIC+DCCAeCgAwIBAgIUZ1ym5U9QrHa2calRMHhQVjxit4EwDQYJKoZIhvcNAQELBQAwFDESMBAGA1UEAwwJVGVzdCBzaWduMB4XDTI2MTIwNDIzNDg0MFoXDTM2MTIwMTIzNDg0MFowFDESMBAGA1UEAwwJVGVzdCBzaWduMIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEArnKH2dHDuIvu8b01vYuMu7lVRUSdp3KtYxTKLos7pZSo347LGeZlNITLAojEiHd0Jc1mn5yXJAdUWQSsJ5HG5XZzXXmtavMuugsXtN52NKRcKV5S3a9cGb7m6pTh3qWv7btogqw4ow2DqH7LLpxpzdvFS5oDXPvZW8DYG2KWWwN+2MHIlnaSiujES9wduJ2to9fw0XuCPxfgZJR2gn2Wjs1wrlst3V/SGIF0LGXwI6Mhmp91NkR02j1U9HgQYjA7hh/Dfd1NRKEoziQHZ21SBKa/v+UycdQ8xMu2Co3TImg4QGksJV65Kkha+l1rJfykb4GtGUoU6TNk3MjuqJ718QIDAQABo0IwQDAdBgNVHQ4EFgQUmyG2NiBxwSuYU/sUOfyH/E3TvccwDwYDVR0TAQH/BAUwAwEB/zAOBgNVHQ8BAf8EBAMCBsAwDQYJKoZIhvcNAQELBQADggEBADYiwVSUqS/VqmuCTuqLKLGgDDfTQzzte+YB1+KyQbaPUV0Of/thiomswC2vQ8V1rd0ifMgN9OUHeKpX39hECize1DYTtNPBkz873uIYLikM6a+Jz3WI0lcquOB0/jTB9VYdY354s0opo4NjsGfJnnlWabDdrBlIVgOEEUI874IhgViV4dFz0boOlqlkoc7xIP4GpnwgCZlJjG9dNm57QsVxdnbMPGGFowS1sOqYUWuARaGLhGruvR3JfKfUim4EV3OYft8eKZqOouN9VcBtFkc92FRz1YuRdlLYyN4MxsUSJOOi2W9rP6jePo1EgUhz8JX7mViWxOl8KYatQhFI6Cw="
    private let signIn = "MIIC+DCCAeCgAwIBAgIUBtEmDMwwMn9CCtD/xldYBmEWDA8wDQYJKoZIhvcNAQELBQAwFDESMBAGA1UEAwwJVGVzdCBhdXRoMB4XDTI2MTIwNDIzNDg0MFoXDTM2MTIwMTIzNDg0MFowFDESMBAGA1UEAwwJVGVzdCBhdXRoMIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAv/msKTUhnh7AVgkSPclFU6WT2zrd8cFaQolCOCtrCIy14wSZtTv9WGTln4rgTbzjCEswWYctgpdToAy9VokhE9ThsORgN813wVYMPd6S3uWJyDD5bUWkt9IYez1aS9Va8P7MKPzKgT/9MxkIlsGDkXbMUeB1dLSwuJmII00rI5eAF2mEzuom2zvAI1AsznBSiVl3juwfmqOS5XZo2usiGKPl+YC59MM/lCtOZKof36mjbzdmMzqjZMFfSM87aDz4CNfJNVP1jIQlqj9mUJMYmafl4/65+by0c4MqyqtJYiCvm96d6RVaBJa921Gcxyz4mO/l+b5urGMoWz8Li0z46QIDAQABo0IwQDAdBgNVHQ4EFgQUu8zUeIAT+JwVaBEB8bUsGMbkh/swDwYDVR0TAQH/BAUwAwEB/zAOBgNVHQ8BAf8EBAMCBaAwDQYJKoZIhvcNAQELBQADggEBADZ0t8zFXczKIuXSEX0igO9xcRsYXqezx9rFsPyS5OH2ii2Dk1q3+0AGXES2HnjWK1Blr0GvDqxxgPTUncRubngIy2W7RaF0VlPRDlXYT17l8lnKzdhXbuX2p0C4upp21UGA3Rfd7KzOMxh/Y6v/mYvcv4FCPYOuO/1rPejbSLBEfM44b15hFXL0YxE2AG/ri8NNmXxmnw/AQ3Q8rPzi7M7MD/17sWDrkDzKgccANBENAVmu/d1nKb2E+4gDyoPKwPBROjmhkmgxN6WLTg2OqSuGbGyyy1RjqsME3vzVNH095ZTl5PYFWiUfjMejC+ik7UORmvUZL047ppxOjiSOLCk="

    func testNonRepudiation() {
        XCTAssertEqual(X509KeyUsage.hasNonRepudiation(der: Data(base64Encoded: signing)!), true)
        XCTAssertEqual(X509KeyUsage.hasNonRepudiation(der: Data(base64Encoded: signIn)!), false)
        XCTAssertNil(X509KeyUsage.hasNonRepudiation(der: Data([1, 2, 3])))
    }

    /// A made-up card: files by id, answering SELECT and READ BINARY like the token applet.
    private func card(_ files: [UInt16: [UInt8]]) -> EidCard {
        var selected: [UInt8] = []
        return EidCard { apdu in
            if apdu[1] == 0xA4 && apdu[2] == 0x04 { return ([], 0x9000) }
            if apdu[1] == 0xA4 {
                guard let file = files[UInt16(apdu[5]) << 8 | UInt16(apdu[6])] else { return ([], 0x6A82) }
                selected = file
                return ([0, 0, UInt8(file.count >> 8), UInt8(file.count & 0xFF)], 0x9000)
            }
            let offset = Int(apdu[2]) << 8 | Int(apdu[3])
            return (Array(selected[offset..<min(selected.count, offset + Int(apdu[4]))]), 0x9000)
        }
    }

    private func certFile(_ base64: String) throws -> [UInt8] {
        let deflated = try (Data(base64Encoded: base64)! as NSData).compressed(using: .zlib) as Data
        return [0, 0, 1, 0, 0, 0, 0x78, 0x9C] + [UInt8](deflated) + [0, 0, 0, 0]
    }

    private func meta(_ cls: UInt8, _ file: UInt16, _ id: UInt8) -> [UInt8] {
        [cls, UInt8(file >> 8), UInt8(file & 0xFF), 1, 0x41, 1, id]
    }

    func testBothPairsAreListedSigningFirst() throws {
        let token = try card([
            0x8FFF: [4, 0, 0x07, 0x80, 0x04, 0x80, 0x09, 0x80, 0x08, 0x80],
            0x8007: meta(1, 0x7102, 1), 0x8004: meta(2, 0x6004, 1),
            0x8009: meta(1, 0x7104, 2), 0x8008: meta(2, 0x6006, 2),
            0x7102: certFile(signIn), 0x6004: [0, 5, 0, 0x60, 0x05, 1, 0],
            0x7104: certFile(signing), 0x6006: [0, 5, 0, 0x60, 0x07, 1, 0],
        ]).readToken()
        XCTAssertEqual(token.certificates.map(\.keyFile), [0x6007, 0x6005])
        XCTAssertEqual(token.certificates.first?.der, Data(base64Encoded: signing))
    }

    func testWithoutIndexTheFixedFilesAreUsed() throws {
        let token = try card([0x7102: certFile(signIn)]).readToken()
        XCTAssertEqual(token.certificates.map(\.keyFile), [0x6005])
    }
}
