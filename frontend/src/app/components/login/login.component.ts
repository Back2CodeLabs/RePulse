import { Component, OnDestroy, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { AuthService, apiError } from '../../services/auth.service';

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div class="center">
      <div class="box">
        <div class="brand"><span class="logo-re">Re</span><span class="logo-pulse">Pulse</span></div>
        <div class="sub">Observabilité des repositories</div>

        @if (step() === 1) {
          <form (ngSubmit)="submitEmail()" autocomplete="on">
            <label>Adresse e-mail professionnelle
              <input type="email" name="email" [(ngModel)]="email" autocomplete="username" required autofocus
                     placeholder="prenom.nom@entreprise.fr" />
            </label>
            <button class="primary" type="submit" [disabled]="busy() || !email.trim()">
              {{ busy() ? 'Envoi du code…' : 'Recevoir un code' }}
            </button>
            <div class="help">Un code à 6 chiffres vous sera envoyé par e-mail.</div>
          </form>
        } @else {
          <form (ngSubmit)="submitCode()">
            <div class="small">Code envoyé à <b>{{ sentTo() }}</b>.</div>
            <label>Code de confirmation
              <input class="code" name="code" [(ngModel)]="code" inputmode="numeric" autocomplete="one-time-code"
                     maxlength="7" pattern="[0-9 ]*" required placeholder="••••••" autofocus />
            </label>
            <button class="primary" type="submit" [disabled]="busy() || !code.trim()">Se connecter</button>
            <div class="row">
              <button type="button" (click)="resend()" [disabled]="cooldown() > 0 || busy()">
                {{ cooldown() > 0 ? 'Renvoyer le code (' + cooldown() + ' s)' : 'Renvoyer le code' }}
              </button>
              <button type="button" (click)="back()">Changer d’adresse</button>
            </div>
          </form>
        }

        @if (message()) {
          <div class="msg" [class.ok]="messageKind() === 'ok'" [class.err]="messageKind() === 'err'">{{ message() }}</div>
        }
      </div>
    </div>
  `,
  styles: [`
    .center { min-height: 100vh; display: flex; align-items: center; justify-content: center; background: #0f172a; padding: 16px; }
    .box { background: white; border-radius: 14px; padding: 32px; width: 100%; max-width: 380px; box-shadow: 0 10px 30px rgba(0,0,0,.35); }
    .brand { font-size: 28px; font-weight: 800; }
    .logo-re { color: #818cf8; } .logo-pulse { color: #0f172a; }
    .sub { color: #64748b; font-size: 13px; margin-bottom: 22px; }
    form { display: flex; flex-direction: column; gap: 12px; }
    label { display: flex; flex-direction: column; gap: 6px; font-size: 13px; font-weight: 600; color: #334155; }
    input { padding: 10px 12px; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 14px; outline: none; }
    input:focus { border-color: #6366f1; }
    .code { font-size: 22px; letter-spacing: .4em; text-align: center; font-family: monospace; }
    button { padding: 8px 14px; border-radius: 8px; border: 1px solid #e2e8f0; background: white; color: #475569; font-size: 13px; cursor: pointer; }
    button:disabled { opacity: .6; cursor: default; }
    .primary { background: #6366f1; border-color: #6366f1; color: white; font-weight: 600; padding: 10px; }
    .primary:hover:not(:disabled) { background: #4f46e5; }
    .row { display: flex; gap: 8px; justify-content: space-between; }
    .help, .small { font-size: 12px; color: #64748b; }
    .msg { margin-top: 16px; padding: 10px 12px; border-radius: 8px; font-size: 13px; background: #f1f5f9; color: #334155; }
    .msg.ok { background: #dcfce7; color: #15803d; }
    .msg.err { background: #fee2e2; color: #b91c1c; }
  `]
})
export class LoginComponent implements OnDestroy {
  private auth = inject(AuthService);
  private router = inject(Router);

  email = '';
  code = '';
  step = signal<1 | 2>(1);
  sentTo = signal('');
  busy = signal(false);
  cooldown = signal(0);
  message = signal('');
  messageKind = signal<'ok' | 'err' | ''>('');
  private timer: ReturnType<typeof setInterval> | null = null;

  private msg(text: string, kind: 'ok' | 'err' | '' = '') { this.message.set(text); this.messageKind.set(kind); }

  private startCooldown(sec: number) {
    this.stopTimer();
    this.cooldown.set(sec);
    this.timer = setInterval(() => {
      this.cooldown.update(v => v - 1);
      if (this.cooldown() <= 0) this.stopTimer();
    }, 1000);
  }

  private stopTimer() { if (this.timer) { clearInterval(this.timer); this.timer = null; } }

  private request() {
    const email = this.email.trim().toLowerCase();
    this.busy.set(true);
    this.msg('');
    this.auth.requestCode(email).subscribe({
      next: () => {
        this.busy.set(false);
        this.sentTo.set(email);
        this.code = '';
        this.step.set(2);
        this.startCooldown(60);
        this.msg('Si cette adresse est autorisée, un code vient d’être envoyé. Pensez à vérifier vos courriers indésirables.', 'ok');
      },
      error: err => { this.busy.set(false); this.msg(apiError(err), 'err'); }
    });
  }

  submitEmail() { if (this.email.trim()) this.request(); }
  resend() { this.request(); }

  submitCode() {
    this.busy.set(true);
    this.msg('');
    this.auth.verify(this.sentTo(), this.code.replace(/\s/g, '')).subscribe({
      next: () => { this.busy.set(false); this.router.navigateByUrl('/'); },
      error: err => { this.busy.set(false); this.msg(apiError(err, 'Code invalide ou expiré'), 'err'); }
    });
  }

  back() {
    this.stopTimer();
    this.cooldown.set(0);
    this.msg('');
    this.step.set(1);
  }

  ngOnDestroy() { this.stopTimer(); }
}
