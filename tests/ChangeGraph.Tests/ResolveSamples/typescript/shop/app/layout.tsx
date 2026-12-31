import Link from 'next/link'

export default function Layout({ children }: { children: React.ReactNode }) {
  return (
    <main>
      <Link href="/orders">Orders</Link> {/* => page.tsx */}
      <Link href="/about">About</Link> {/* => page.tsx */}
      <Link href="/nowhere">Not here</Link> {/* => none */}
      {children}
    </main>
  )
}
