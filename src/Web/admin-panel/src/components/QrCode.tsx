import { Image } from '@mantine/core'
import QRCode from 'qrcode'
import { useEffect, useState } from 'react'

export function QrCode({ value, alt = 'QR code for the authenticator app' }: { value: string, alt?: string }) {
  const [src, setSrc] = useState<string>()
  useEffect(() => {
    let current = true
    void QRCode.toDataURL(value, { margin: 1, width: 160 }).then(url => current && setSrc(url))
    return () => {
      current = false
    }
  }, [value])

  return <Image src={src} w={160} h={160} alt={alt} bg="white" radius="sm" />
}
