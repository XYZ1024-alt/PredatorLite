import { defineConfig } from 'astro/config';
import { unified } from '@astrojs/markdown-remark';
import starlight from '@astrojs/starlight';

export default defineConfig({
  site: 'https://xyz1024-alt.github.io',
  base: '/PredatorLite',
  image: {
    layout: 'constrained',
    objectFit: 'contain',
  },
  markdown: {
    processor: unified(),
  },
  integrations: [
    starlight({
      title: 'PredatorLite',
      description:
        'A lightweight, ordinary-user, safety-first PredatorSense alternative for Acer Predator laptops on Windows 11 24H2.',
      logo: {
        src: './src/assets/logo.png',
        alt: 'PredatorLite',
      },
      favicon: '/favicon.ico',
      head: [
        {
          tag: 'meta',
          attrs: {
            name: 'color-scheme',
            content: 'light dark',
          },
        },
        {
          tag: 'link',
          attrs: {
            rel: 'icon',
            type: 'image/png',
            href: '/PredatorLite/favicon.png',
          },
        },
        {
          tag: 'meta',
          attrs: {
            name: 'theme-color',
            media: '(prefers-color-scheme: dark)',
            content: '#070a0f',
          },
        },
        {
          tag: 'meta',
          attrs: {
            name: 'theme-color',
            media: '(prefers-color-scheme: light)',
            content: '#ffffff',
          },
        },
      ],
      components: {
        PageTitle: './src/components/PageTitle.astro',
      },
      defaultLocale: 'root',
      locales: {
        root: {
          label: 'English',
          lang: 'en',
        },
        'zh-cn': {
          label: '简体中文',
          lang: 'zh-CN',
        },
      },
      social: [
        {
          icon: 'github',
          label: 'GitHub',
          href: 'https://github.com/XYZ1024-alt/PredatorLite',
        },
      ],
      editLink: {
        baseUrl: 'https://github.com/XYZ1024-alt/PredatorLite/edit/main/docs/',
      },
      customCss: ['./src/styles/custom.css'],
      sidebar: [
        {
          label: 'Getting Started',
          translations: {
            'zh-CN': '快速开始',
          },
          items: [
            { slug: 'getting-started/installation' },
            { slug: 'getting-started/compatibility' },
            { slug: 'getting-started/quick-start' },
          ],
        },
        {
          label: 'Features',
          translations: {
            'zh-CN': '功能指南',
          },
          items: [
            { slug: 'features/operating-modes' },
            { slug: 'features/fan-control' },
            { slug: 'features/lighting-and-device' },
            { slug: 'features/acer-services' },
          ],
        },
        {
          label: 'Safety & Trust',
          translations: {
            'zh-CN': '安全与隐私',
          },
          items: [
            { slug: 'safety/hardware-safety' },
            { slug: 'safety/protocol-provenance' },
            { slug: 'safety/privacy-and-security' },
          ],
        },
        {
          label: 'Development',
          translations: {
            'zh-CN': '架构与开发',
          },
          items: [
            { slug: 'development/architecture' },
            { slug: 'development/building-and-testing' },
            { slug: 'development/performance' },
            { slug: 'development/contributing' },
          ],
        },
      ],
    }),
  ],
});
