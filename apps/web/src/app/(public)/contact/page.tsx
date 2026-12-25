/**
 * Contact Page
 *
 * Contact form page with:
 * - Functional form with validation
 * - Subject dropdown (the keys the backend accepts)
 * - A hidden honeypot field (#5266)
 * - What happens to the message: it reaches the MeepleAI team and is kept for 90 days
 * - Bilingual support (IT/EN) via i18n
 *
 * #5266: the page promises no response time. The message is kept and shown to the admins
 * (`/admin/users/contact-messages`), who are notified; there is no reply deadline to promise.
 */

'use client';

import { useState } from 'react';

import { useRouter } from 'next/navigation';

import { Btn } from '@/components/ui/btn';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/data-display/card';
import { Button } from '@/components/ui/primitives/button';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { useTranslation } from '@/hooks/useTranslation';
import { api } from '@/lib/api';
import { CONTACT_SUBJECT_KEYS } from '@/lib/api/clients/contactClient';

type FormState = {
  name: string;
  email: string;
  subject: string;
  message: string;
  /** Honeypot: hidden from people, so it stays empty unless a bot fills every field. */
  website: string;
};

type FormStatus = 'idle' | 'sending' | 'success' | 'error';

const EMPTY_FORM: FormState = {
  name: '',
  email: '',
  subject: '',
  message: '',
  website: '',
};

export default function ContactPage() {
  useDocumentTitle('Contattaci · MeepleAI');
  const router = useRouter();
  const { t } = useTranslation();

  const [formData, setFormData] = useState<FormState>(EMPTY_FORM);
  const [status, setStatus] = useState<FormStatus>('idle');

  const handleChange = (
    e: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>
  ) => {
    const { name, value } = e.target;
    setFormData(prev => ({ ...prev, [name]: value }));
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setStatus('sending');

    try {
      await api.contact.send({
        name: formData.name,
        email: formData.email,
        subject: formData.subject,
        message: formData.message,
        website: formData.website,
      });
      setStatus('success');
      setFormData(EMPTY_FORM);
    } catch {
      setStatus('error');
    }
  };

  return (
    <div className="min-h-dvh bg-background py-8 px-4">
      <div className="max-w-4xl mx-auto">
        {/* Header */}
        <div className="mb-8 text-center">
          <h1 className="text-3xl font-bold text-foreground" data-testid="contact-heading">
            {t('pages.contact.title')}
          </h1>
          <p className="text-muted-foreground mt-2 max-w-2xl mx-auto">
            {t('pages.contact.description')}
          </p>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-3 gap-8">
          {/* Contact Form */}
          <Card className="md:col-span-2">
            <CardHeader>
              <CardTitle className="text-lg">{t('pages.contact.form.title')}</CardTitle>
            </CardHeader>
            <CardContent>
              <form onSubmit={handleSubmit} className="space-y-4">
                {/* Name Field */}
                <div>
                  <label htmlFor="name" className="block text-sm font-medium text-foreground mb-1">
                    {t('pages.contact.form.name')}
                  </label>
                  <input
                    type="text"
                    id="name"
                    name="name"
                    value={formData.name}
                    onChange={handleChange}
                    required
                    placeholder={t('pages.contact.form.namePlaceholder')}
                    className="w-full px-3 py-2 border border-input rounded-md bg-card/90 backdrop-blur-[12px] dark:bg-card dark:backdrop-blur-none text-foreground placeholder-slate-400 focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                  />
                </div>

                {/* Email Field */}
                <div>
                  <label htmlFor="email" className="block text-sm font-medium text-foreground mb-1">
                    {t('pages.contact.form.email')}
                  </label>
                  <input
                    type="email"
                    id="email"
                    name="email"
                    value={formData.email}
                    onChange={handleChange}
                    required
                    placeholder={t('pages.contact.form.emailPlaceholder')}
                    className="w-full px-3 py-2 border border-input rounded-md bg-card/90 backdrop-blur-[12px] dark:bg-card dark:backdrop-blur-none text-foreground placeholder-slate-400 focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                  />
                </div>

                {/* Subject Field */}
                <div>
                  <label
                    htmlFor="subject"
                    className="block text-sm font-medium text-foreground mb-1"
                  >
                    {t('pages.contact.form.subject')}
                  </label>
                  <select
                    id="subject"
                    name="subject"
                    value={formData.subject}
                    onChange={handleChange}
                    required
                    className="w-full px-3 py-2 border border-input rounded-md bg-card/90 backdrop-blur-[12px] dark:bg-card dark:backdrop-blur-none text-foreground focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                  >
                    <option value="">{t('pages.contact.form.subjectPlaceholder')}</option>
                    {CONTACT_SUBJECT_KEYS.map(key => (
                      <option key={key} value={key}>
                        {t(`pages.contact.subjects.${key}`)}
                      </option>
                    ))}
                  </select>
                </div>

                {/* Message Field */}
                <div>
                  <label
                    htmlFor="message"
                    className="block text-sm font-medium text-foreground mb-1"
                  >
                    {t('pages.contact.form.message')}
                  </label>
                  <textarea
                    id="message"
                    name="message"
                    value={formData.message}
                    onChange={handleChange}
                    required
                    rows={5}
                    placeholder={t('pages.contact.form.messagePlaceholder')}
                    className="w-full px-3 py-2 border border-input rounded-md bg-card/90 backdrop-blur-[12px] dark:bg-card dark:backdrop-blur-none text-foreground placeholder-slate-400 focus:ring-2 focus:ring-blue-500 focus:border-transparent resize-none"
                  />
                </div>

                {/*
                  Honeypot (#5266): off screen, out of the accessibility tree and out of the tab
                  order, so a person leaves it empty. The server answers 200 to a filled one but
                  does not keep the message.
                */}
                <div aria-hidden="true" className="sr-only" data-testid="contact-honeypot">
                  <label htmlFor="website">{t('pages.contact.form.honeypot')}</label>
                  <input
                    type="text"
                    id="website"
                    name="website"
                    value={formData.website}
                    onChange={handleChange}
                    tabIndex={-1}
                    autoComplete="off"
                  />
                </div>

                {/* Submit Button */}
                <Btn
                  type="submit"
                  variant="primary"
                  entity="game"
                  size="lg"
                  fullWidth
                  disabled={status === 'sending'}
                >
                  {status === 'sending'
                    ? t('pages.contact.form.sending')
                    : t('pages.contact.form.submit')}
                </Btn>

                {/* Status Messages */}
                {status === 'success' && (
                  <p
                    role="status"
                    className="text-green-600 dark:text-green-400 text-sm text-center"
                  >
                    {t('pages.contact.form.success')}
                  </p>
                )}
                {status === 'error' && (
                  <p role="alert" className="text-red-600 dark:text-red-400 text-sm text-center">
                    {t('pages.contact.form.error')}
                  </p>
                )}
              </form>
            </CardContent>
          </Card>

          {/* What happens to the message */}
          <div className="space-y-4">
            <Card data-testid="contact-what-happens">
              <CardHeader>
                <CardTitle className="text-lg">{t('pages.contact.info.title')}</CardTitle>
              </CardHeader>
              <CardContent>
                <p className="text-sm text-muted-foreground">{t('pages.contact.info.content')}</p>
              </CardContent>
            </Card>
          </div>
        </div>

        {/* Footer Navigation */}
        <div className="mt-12 flex flex-col sm:flex-row justify-between items-center gap-4 pt-8 border-t border-border">
          <Button variant="ghost" onClick={() => router.push('/')}>
            ← {t('pages.contact.nav.home')}
          </Button>
          <Button variant="outline" onClick={() => router.push('/faq')}>
            {t('pages.contact.nav.faq')} →
          </Button>
        </div>
      </div>
    </div>
  );
}
