integer i;
                    float f;
                    vector v;
                    string s;
                    list l;
                    rotation r;

                    f() {
                      integer i;
                    }

                    g() {
                     integer i = 0;
                     for (i = 0; i < 999; i++) {
                        f();
                     }
                    }

                    integer h() {
                     g();
                     return 1;
                    }

                    integer k = h();

                    default { state_entry() {} }
                    